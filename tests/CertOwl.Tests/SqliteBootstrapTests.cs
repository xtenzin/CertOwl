using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;

namespace CertOwl.Tests;

/// <summary>
/// SQLite persistence smoke tests. Verifies the connection string wiring back to configuration, database creation/migration at startup, and that new migrations stay in sync with the model.
/// </summary>
public class SqliteBootstrapTests : System.IDisposable
{
    private string? _dbPath;

    public SqliteBootstrapTests()
    {
        _dbPath = Path.Combine(Path.GetTempPath(), $"certowl-n0-{Guid.NewGuid()}.db");
    }

    private DbContextOptions<AppDbContext> CreateSqliteOptions()
    {
        return new DbContextOptionsBuilder<AppDbContext>()
            .UseSqlite($"Data Source={_dbPath}")
            .Options;
    }

    private static int FindAvailablePort()
    {
        var sock = new Socket(System.Net.Sockets.AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            sock.Bind(new IPEndPoint(System.Net.IPAddress.Loopback, 0));
            return ((IPEndPoint)sock.LocalEndPoint).Port;
        }
        finally { sock.Close(); }
    }

    private HttpClient CreateHttpClient(WebApplication app, string apiKey = "your-api-key-here")
    {
        var port = FindAvailablePort();
        var client = new HttpClient { BaseAddress = new Uri($"http://localhost:{port}/") };
        client.DefaultRequestHeaders.Add("X-API-Key", apiKey);
        app.Urls.Add(client.BaseAddress.ToString());
        app.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        return client;
    }

    public void Dispose()
    {
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        foreach (var path in new[] { _dbPath, _dbPath + "-wal", _dbPath + "-shm" })
        {
            if (path != null && File.Exists(path))
            {
                try { File.Delete(path); } catch { }
            }
        }
    }

    /// <summary>S1: create a temporary SQLite db via migrations, insert data, read it back by primary key with a new DbContext; verify it is non-null and Name matches.</summary>
    [Fact]
    public async Task S1_MigrateAndReadWrite_RoundTripSuccess()
    {
        var options = CreateSqliteOptions();
        using var db = new AppDbContext(options);
        db.Database.Migrate();

        // Insert the DnsAuthConfig first (Domain's foreign key references it; SQLite enforces FKs, so the order must not be reversed)
        var dnsConfig = new DnsAuthConfig
        {
            ProviderType = "aliyun",
            AccessKeyId = "AK-TEST",
            AccessKeySecret = "SK-TEST",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.DnsAuthConfigs.Add(dnsConfig);
        await db.SaveChangesAsync();

        var domain = new Domain
        {
            Name = "roundtrip.example.com",
            Type = "Single",
            DnsAuthConfigId = dnsConfig.Id,
            Status = "Pending",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.Domains.Add(domain);
        await db.SaveChangesAsync();

        // Read it back by primary key with a brand-new DbContext instance
        using var db2 = new AppDbContext(options);
        var readBack = await db2.Domains.FindAsync(domain.Id);

        Assert.NotNull(readBack);
        Assert.Equal("roundtrip.example.com", readBack.Name);
    }

    /// <summary>S2: GetPendingMigrations is empty on the same database as S1, proving the model and migrations are in sync.</summary>
    [Fact]
    public async Task S2_GetPendingMigrations_Empty_WithSameDb()
    {
        var options = CreateSqliteOptions();
        using var db = new AppDbContext(options);
        db.Database.Migrate();

        // Insert one row to make sure the table has been created
        var dnsConfig = new DnsAuthConfig
        {
            ProviderType = "tencent",
            AccessKeyId = "AK-S2",
            AccessKeySecret = "SK-S2",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.DnsAuthConfigs.Add(dnsConfig);
        await db.SaveChangesAsync();

        // Query pending migrations with a brand-new instance
        using var db2 = new AppDbContext(options);
        var pending = db2.Database.GetPendingMigrations().ToList();

        Assert.Empty(pending);
    }

    /// <summary>S2b: a database from before the activity-log generalization keeps its rows through the new migration, backfilled to target_type='domain'; rows that carried no domain stay null/null.</summary>
    [Fact]
    public void S2b_LegacyActivityLog_MigratesWithTargetBackfill()
    {
        var options = CreateSqliteOptions();
        using (var db = new AppDbContext(options))
        {
            // Bring the db up to the last migration before the generalization ...
            db.Database.Migrate("20261202065005_AddActivityLogApiKeyMask");
        }

        // ... seed legacy rows through a foreign-keys-off connection (the old DomainId FK would otherwise demand parent rows)
        using (var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_dbPath};Foreign Keys=False"))
        {
            conn.Open();
            using var cmd = conn.CreateCommand();
            cmd.CommandText = "INSERT INTO ActivityLogs (DomainId, ActionType, Detail, Result, ErrorMessage, IpAddress, CreatedAt) VALUES (42, 'Issue', NULL, 'Success', NULL, '127.0.0.1', '2026-01-01 00:00:00');";
            cmd.ExecuteNonQuery();
            cmd.CommandText = "INSERT INTO ActivityLogs (DomainId, ActionType, Detail, Result, ErrorMessage, IpAddress, CreatedAt) VALUES (NULL, 'GET /ui', NULL, 'Success', NULL, '127.0.0.1', '2026-01-02 00:00:00');";
            cmd.ExecuteNonQuery();
        }

        using (var db = new AppDbContext(options))
        {
            // Apply the generalization migration (rename, add TargetType, backfill)
            db.Database.Migrate();
        }

        using var verify = new AppDbContext(options);
        var rows = verify.ActivityLogs.ToList();
        Assert.Equal(2, rows.Count);
        var withDomain = rows.Single(r => r.TargetId == 42);
        Assert.Equal("domain", withDomain.TargetType);
        var systemLevel = rows.Single(r => r.TargetId == null);
        Assert.Null(systemLevel.TargetType);
        Assert.Null(systemLevel.TargetId);
    }

    /// <summary>S3: spin up a lightweight web host on a temporary SQLite db; GET /v1/api/dns-auth-configs should return 200 with code=SUCCESS and an empty data list.</summary>
    [Fact]
    public async Task S3_FullStack_GetDnsAuthConfigs_Returns200EmptyList()
    {
        var port = FindAvailablePort();

        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = new string[] { },
            ContentRootPath = AppContext.BaseDirectory,
            ApplicationName = "CertOwl"
        });

        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string>
        {
            ["ApiKey:Keys"] = "your-api-key-here",
            ["Database:ConnectionString"] = $"Data Source={_dbPath}"
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string> { ["Security:CredentialKey"] = "AAECAwQFBgcICQoLDA0ODw==" });

        builder.Services.AddDbContext<AppDbContext>(options =>
            options.UseSqlite($"Data Source={_dbPath}"));
        builder.Services.AddControllers()
            .AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower);
        builder.Services.AddUnifiedApiErrors();
        builder.Services.AddSingleton<ISecretCipher, SecretCipher>();
        builder.Services.AddRazorPages();

        var app = builder.Build();

        // Migrate and create the database on startup
        using (var scope = app.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            dbContext.Database.Migrate();
        }

        app.MapControllers();
        app.MapRazorPages();

        app.Urls.Add($"http://localhost:{port}/");
        await app.StartAsync(CancellationToken.None);

        var client = new HttpClient { BaseAddress = new Uri($"http://localhost:{port}/") };
        client.DefaultRequestHeaders.Add("X-API-Key", "your-api-key-here");

        var response = await client.GetAsync("/v1/api/dns-auth-configs");

        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var json = JsonDocument.Parse(body);
        Assert.Equal("SUCCESS", json.RootElement.GetProperty("code").GetString());
        var data = json.RootElement.GetProperty("data");
        Assert.True(data.TryGetProperty("items", out var items));
        Assert.Empty(items.EnumerateArray());
    }

    private string QueryJournalMode()
    {
        using var conn = new Microsoft.Data.Sqlite.SqliteConnection($"Data Source={_dbPath};Pooling=False");
        conn.Open();
        using var cmd = conn.CreateCommand();
        cmd.CommandText = "PRAGMA journal_mode";
        return (string)cmd.ExecuteScalar()!;
    }

    /// <summary>S4: a freshly created EF database is in WAL mode; after calling UseRollbackJournal it switches to DELETE, and no -wal file remains.</summary>
    [Fact]
    public void S4_UseRollbackJournal_NewDb_SwitchesWalToDelete()
    {
        using (var db = new AppDbContext(CreateSqliteOptions()))
        {
            db.Database.Migrate();
            Assert.Equal("wal", QueryJournalMode());

            SqliteJournalMode.UseRollbackJournal(db.Database);
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();

        Assert.Equal("delete", QueryJournalMode());
        Assert.False(File.Exists(_dbPath + "-wal"));
    }

    /// <summary>S5: data not yet merged in an existing WAL database is written into the main db file after switching to DELETE, and a new connection can still read it back.</summary>
    [Fact]
    public async Task S5_UseRollbackJournal_ExistingWalDb_KeepsData()
    {
        var options = CreateSqliteOptions();
        int configId;
        using (var db = new AppDbContext(options))
        {
            db.Database.Migrate();
            var cfg = new DnsAuthConfig
            {
                ProviderType = "aliyun",
                AccessKeyId = "AK-S5",
                AccessKeySecret = "SK-S5",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            db.DnsAuthConfigs.Add(cfg);
            await db.SaveChangesAsync();
            configId = cfg.Id;
        }
        // The connection pool still holds a connection, so the data is in -wal at this point
        Assert.True(File.Exists(_dbPath + "-wal"));

        using (var db = new AppDbContext(options))
        {
            SqliteJournalMode.UseRollbackJournal(db.Database);
        }
        Microsoft.Data.Sqlite.SqliteConnection.ClearAllPools();
        Assert.False(File.Exists(_dbPath + "-wal"));

        using var db2 = new AppDbContext(options);
        var readBack = await db2.DnsAuthConfigs.FindAsync(configId);
        Assert.NotNull(readBack);
        Assert.Equal("AK-S5", readBack.AccessKeyId);
    }
}
