using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Middleware;
using CertOwl.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CertOwl.Tests;

/// <summary>
/// R3 (HI04-003, rules 40-42, CI15-003): the retention cleanup — the service deletes only the
/// expired rows, 0 means unlimited, and the endpoint reports the deleted count.
/// </summary>
public class LogCleanupServiceTests : IDisposable
{
    private readonly TestSqliteDatabase _sqlite = new();
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly WebApplication _app;
    private readonly string _baseUrl;

    public LogCleanupServiceTests()
    {
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_sqlite.ConnString).Options;
        var port = FindAvailablePort();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = new string[] { },
            ContentRootPath = AppContext.BaseDirectory,
            ApplicationName = "CertOwl"
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string> { ["ApiKey:Keys"] = "your-api-key-here", ["Security:CredentialKey"] = TestCredentialKey.Base64 });
        builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlite(_sqlite.ConnString));
        builder.Services.AddControllers().AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower);
        builder.Services.AddUnifiedApiErrors();
        builder.Services.AddSingleton<ILogger<ApiKeyAuthenticationMiddleware>, NullLogger<ApiKeyAuthenticationMiddleware>>();
        builder.Services.AddSingleton<ISecretCipher, SecretCipher>();
        builder.Services.AddScoped<AppSettingService>();
        builder.Services.AddScoped<ActivityLogCleanupService>();

        var app = builder.Build();
        using (var scope = app.Services.CreateScope())
        {
            scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.Migrate();
        }
        app.UseMiddleware<ApiKeyAuthenticationMiddleware>();
        app.MapControllers();
        _app = app;
        _baseUrl = $"http://localhost:{port}";
        app.Urls.Add(_baseUrl);
        app.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
    }
    private static int FindAvailablePort()
    {
        var sock = new Socket(System.Net.Sockets.AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            sock.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
            return ((System.Net.IPEndPoint)sock.LocalEndPoint).Port;
        }
        finally { sock.Close(); }
    }

    private async Task<int> PostCleanupAsync()
    {
        using var client = new HttpClient { BaseAddress = new Uri(_baseUrl) };
        client.DefaultRequestHeaders.Add("X-API-Key", "your-api-key-here");
        var response = await client.PostAsync("/v1/api/activity-logs/cleanup", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var root = JsonDocument.Parse(await response.Content.ReadAsStringAsync()).RootElement;
        return root.GetProperty("data").GetProperty("deleted_count").GetInt32();
    }

    // Seeds one old log (100 days ago) and one recent one (1 day ago).
    private async Task<int> SeedLogsAsync()
    {
        using var db = new AppDbContext(_options);
        var now = DateTime.UtcNow;
        db.ActivityLogs.Add(new ActivityLog { ActionType = "Issue", Result = "Success", CreatedAt = now.AddDays(-100) });
        db.ActivityLogs.Add(new ActivityLog { ActionType = "Issue", Result = "Success", CreatedAt = now.AddDays(-1) });
        await db.SaveChangesAsync();
        return 2;
    }

    [Fact]
    public async Task Cleanup_KeepsRecent_DropsOld_ReportsCount()
    {
        await SeedLogsAsync();
        using (var db = new AppDbContext(_options))
        {
            var settings = new AppSettingService(db);
            await settings.SetRetentionDaysAsync(90);
        }
        var deleted = await PostCleanupAsync();
        Assert.Equal(1, deleted);
        using var check = new AppDbContext(_options);
        var rest = await check.ActivityLogs.ToListAsync();
        var log = Assert.Single(rest);
        Assert.True((DateTime.UtcNow - log.CreatedAt).TotalDays < 5); // the recent entry survived
    }

    [Fact]
    public async Task Cleanup_UnlimitedRetention_DeletesNothing()
    {
        await SeedLogsAsync();
        using (var db = new AppDbContext(_options))
        {
            var settings = new AppSettingService(db);
            await settings.SetRetentionDaysAsync(0);
        }
        var deleted = await PostCleanupAsync();
        Assert.Equal(0, deleted);
        using var check = new AppDbContext(_options);
        Assert.Equal(2, await check.ActivityLogs.CountAsync()); // rule 42 / CI15-003
    }

    [Fact]
    public async Task Cleanup_DefaultRetention_DeletesOldLogs()
    {
        await SeedLogsAsync(); // no retention row: the 90-day default applies (rule 40)
        var deleted = await PostCleanupAsync();
        Assert.Equal(1, deleted);
    }

    public void Dispose()
    {
        try { _app.StopAsync(CancellationToken.None).GetAwaiter().GetResult(); } catch { }
        _sqlite.Dispose();
    }
}
