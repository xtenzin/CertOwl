using System;
using System.Collections.Generic;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CertOwl.CloudPlatforms.HuaweiCloud;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Middleware;
using CertOwl.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CertOwl.Tests;

/// <summary>
/// List pagination is opt-in: no parameters returns the full list with null page fields
/// (compatibility for existing callers); page/page_size page with a fixed allowed size set.
/// </summary>
public class PaginationTests : IDisposable
{
    private readonly TestSqliteDatabase _sqlite = new();
    private readonly WebApplication _app;
    private readonly HttpClient _client;
    private readonly string _baseUrl;

    public PaginationTests()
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
            ["ApiKey:Keys"] = "your-api-key-here"
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string> { ["Security:CredentialKey"] = "AAECAwQFBgcICQoLDA0ODw==" });
        builder.Services.AddDbContext<AppDbContext>(options => options.UseSqlite(_sqlite.ConnString));
        builder.Services.AddControllers()
            .AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower);
        builder.Services.AddUnifiedApiErrors();
        builder.Services.AddSingleton<ISecretCipher, SecretCipher>();
        builder.Services.AddSingleton<ILogger<ApiKeyAuthenticationMiddleware>, NullLogger<ApiKeyAuthenticationMiddleware>>();
        builder.Services.AddScoped<IIssuer, CertesIssuer>();
        builder.Services.AddScoped<IssuanceService>();
        builder.Services.AddScoped<CertificateService>();
        builder.Services.AddScoped<IScmClient, HuaweiCloudScmClient>();
        builder.Services.AddScoped<IPlatformRegistry>(sp => new PlatformRegistry(new IProviderComponent[] {
            sp.GetRequiredService<IScmClient>(),
        }));
        builder.Services.AddScoped<CertificateSyncService>();

        var app = builder.Build();
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Database.Migrate();
            var cfg = new DnsAuthConfig
            {
                ProviderType = "HuaweiCloud",
                AccessKeyId = "test-access-key",
                AccessKeySecret = "test-secret",
                Name = "pager-config",
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            db.DnsAuthConfigs.Add(cfg);
            db.SaveChanges(); // the autoincrement id must exist before domains reference it
            for (var i = 1; i <= 25; i++)
            {
                db.Domains.Add(new Domain
                {
                    Name = $"p{i:D2}.pager.test",
                    Type = "Single",
                    DnsAuthConfigId = cfg.Id,
                    Status = "Pending",
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                });
            }
            db.SaveChanges();
        }

        app.UseMiddleware<ApiKeyAuthenticationMiddleware>();
        app.MapControllers();
        _app = app;
        _baseUrl = $"http://localhost:{port}/";
        app.Urls.Add(_baseUrl);
        app.StartAsync(CancellationToken.None).GetAwaiter().GetResult();

        _client = new HttpClient { BaseAddress = new Uri(_baseUrl) };
        _client.DefaultRequestHeaders.Add("X-API-Key", "your-api-key-here");
    }

    [Fact]
    public async Task NoParams_returns_the_full_list_with_null_page_fields()
    {
        var data = await GetData("/v1/api/Domains");
        Assert.Equal(25, data.GetProperty("items").GetArrayLength());
        Assert.Equal(25, data.GetProperty("total").GetInt32());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("page").ValueKind);
        Assert.Equal(JsonValueKind.Null, data.GetProperty("page_size").ValueKind);
    }

    [Fact]
    public async Task Page_only_pages_with_the_default_size_10()
    {
        var data = await GetData("/v1/api/Domains?page=2");
        Assert.Equal(10, data.GetProperty("items").GetArrayLength());
        Assert.Equal(10, data.GetProperty("page_size").GetInt32());
        Assert.Equal(2, data.GetProperty("page").GetInt32());
    }

    [Fact]
    public async Task Allowed_size_15_pages_by_15()
    {
        var first = await GetData("/v1/api/Domains?page=1&page_size=15");
        var second = await GetData("/v1/api/Domains?page=2&page_size=15");
        Assert.Equal(15, first.GetProperty("items").GetArrayLength());
        Assert.Equal(10, second.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Size_outside_the_allowed_set_falls_back_to_10()
    {
        var data = await GetData("/v1/api/Domains?page=1&page_size=7");
        Assert.Equal(10, data.GetProperty("page_size").GetInt32());
        Assert.Equal(10, data.GetProperty("items").GetArrayLength());
    }

    [Fact]
    public async Task Size_100_returns_everything_in_one_page()
    {
        var data = await GetData("/v1/api/Domains?page=1&page_size=100");
        Assert.Equal(25, data.GetProperty("items").GetArrayLength());
        Assert.Equal(100, data.GetProperty("page_size").GetInt32());
    }

    [Fact]
    public void Normalize_covers_the_opt_in_rules()
    {
        Assert.Equal((false, 1, 10), Pagination.Normalize(null, null));
        Assert.Equal((true, 1, 10), Pagination.Normalize(null, 7));   // disallowed -> default
        Assert.Equal((true, 3, 10), Pagination.Normalize(3, null));    // page only -> default size
        Assert.Equal((true, 1, 50), Pagination.Normalize(0, 50));      // page < 1 -> page 1
        Assert.Equal((true, 2, 30), Pagination.Normalize(2, 30));
    }

    private async Task<JsonElement> GetData(string path)
    {
        var resp = await _client.GetAsync(path);
        resp.EnsureSuccessStatusCode();
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        return doc.RootElement.GetProperty("data").Clone();
    }

    private static int FindAvailablePort()
    {
        var sock = new Socket(System.Net.Sockets.AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            sock.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            return ((IPEndPoint)sock.LocalEndPoint!).Port;
        }
        finally { sock.Close(); }
    }

    public void Dispose()
    {
        _sqlite.Dispose();
        _client?.Dispose();
        try { _app?.StopAsync(CancellationToken.None).GetAwaiter().GetResult(); } catch { }
    }
}
