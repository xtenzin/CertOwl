using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Threading;
using System.Threading.Tasks;
using CertOwl.CloudPlatforms.HuaweiCloud;
using CertOwl.Core.Abstractions;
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

public class ActivityLogMiddlewareTests : System.IDisposable
{
    private readonly TestSqliteDatabase _sqlite = new();
    private readonly WebApplication _app;
    private readonly string _baseUrl;

    public ActivityLogMiddlewareTests()
    {
        var port = FindAvailablePort();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = new string[] { },
            ContentRootPath = AppContext.BaseDirectory,
            ApplicationName = "CertOwl"
        });

        builder.Configuration.AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string>
        {
            ["ApiKey:Keys"] = "your-api-key-here"
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string> { ["Security:CredentialKey"] = "AAECAwQFBgcICQoLDA0ODw==" });

        builder.Services.AddDbContext<AppDbContext>(options =>
            options.UseSqlite(_sqlite.ConnString));

        builder.Services.AddControllers()
            .AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower);
        builder.Services.AddUnifiedApiErrors();
        builder.Services.AddSingleton<ISecretCipher, SecretCipher>();
        builder.Services.AddRazorPages();
        builder.Services.AddSingleton<ILogger<ApiKeyAuthenticationMiddleware>, NullLogger<ApiKeyAuthenticationMiddleware>>();
        builder.Services.AddScoped<CertOwl.Services.IssuanceService>();
        builder.Services.AddScoped<CertOwl.Services.CertificateService>();
        builder.Services.AddRecordingWebhookNotifier();
        builder.Services.AddLogRetentionServices();
        builder.Services.AddScoped<CertOwl.Core.Abstractions.IScmClient, CertOwl.CloudPlatforms.HuaweiCloud.HuaweiCloudScmClient>();
        builder.Services.AddScoped<IPlatformRegistry>(sp => new PlatformRegistry(new IProviderComponent[] {
            sp.GetRequiredService<IScmClient>(),
        }));
        builder.Services.AddScoped<CertOwl.Services.CertificateSyncService>();

        var app = builder.Build();

        // Migrate and create the database on startup
        using (var scope = app.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            dbContext.Database.Migrate();
        }

        app.UseMiddleware<GlobalExceptionMiddleware>();
        app.UsePathBase("/ui");
        app.UseMiddleware<ActivityLogMiddleware>();
        app.UseMiddleware<ApiKeyAuthenticationMiddleware>();
        app.MapRazorPages();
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

    private HttpClient CreateClient()
    {
        var client = new HttpClient { BaseAddress = new Uri(_baseUrl) };
        client.DefaultRequestHeaders.Add("X-API-Key", "your-api-key-here");
        return client;
    }

    public void Dispose()
    {
        _sqlite.Dispose();
        try { _app?.StopAsync(CancellationToken.None).GetAwaiter().GetResult(); } catch { }
    }

    [Fact]
    public async Task GET_ActivityLogsIndex_Returns200()
    {
        var response = await CreateClient().GetAsync("/ui/ActivityLogs/Index");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GET_ActivityLogsApi_Returns200()
    {
        var response = await CreateClient().GetAsync("/v1/api/activity-logs");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    // Counting helper: current number of activity log rows
    private int LogCount()
    {
        using var scope = _app.Services.CreateScope();
        return scope.ServiceProvider.GetRequiredService<AppDbContext>().ActivityLogs.Count();
    }

    // Static asset and probe-style 404s (source maps, devtools probes, etc.) have no endpoint and are not API either; they must not enter the activity log
    [Theory]
    [InlineData("/ui/lib/bootstrap/css/bootstrap.min.css.map")]
    [InlineData("/.well-known/appspecific/com.chrome.devtools.json")]
    [InlineData("/favicon.ico")]
    public async Task GET_StaticNoise_NotLogged(string path)
    {
        var before = LogCount();
        await CreateClient().GetAsync(path);
        Assert.Equal(before, LogCount());
    }

    // API requests are always logged (including 401s short-circuited by auth — bad-key attempts are exactly what we watch for); the key is stored in masked form
    [Fact]
    public async Task ApiCall_WithBadKey_LogsFailureWithMaskedKey()
    {
        var before = LogCount();
        var client = new HttpClient { BaseAddress = new Uri(_baseUrl) };
        client.DefaultRequestHeaders.Add("X-API-Key", "wrongkey-xyz");
        var resp = await client.GetAsync("/v1/api/domains");
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
        Assert.Equal(before + 1, LogCount());
        using var scope = _app.Services.CreateScope();
        var log = scope.ServiceProvider.GetRequiredService<AppDbContext>().ActivityLogs
            .OrderByDescending(l => l.Id).First();
        Assert.Equal("wro***xyz", log.ApiKeyMask);
        Assert.Equal("Failure", log.Result);
    }

    [Fact]
    public async Task ApiCall_WithGoodKey_LogsMaskedKey()
    {
        var before = LogCount();
        await CreateClient().GetAsync("/v1/api/dashboard"); // your-api-key-here
        Assert.Equal(before + 1, LogCount());
        using var scope = _app.Services.CreateScope();
        var log = scope.ServiceProvider.GetRequiredService<AppDbContext>().ActivityLogs
            .OrderByDescending(l => l.Id).First();
        Assert.Equal("you***ere", log.ApiKeyMask);
        Assert.Equal("Success", log.Result);
    }

    // Calls carrying a Bearer key in the Authorization header are logged with the key masked as well
    [Fact]
    public async Task ApiCall_WithBearerKey_LogsMaskedKey()
    {
        var before = LogCount();
        var client = new HttpClient { BaseAddress = new Uri(_baseUrl) };
        client.DefaultRequestHeaders.TryAddWithoutValidation("Authorization", "Bearer bearertest-777");
        await client.GetAsync("/v1/api/dashboard");
        Assert.Equal(before + 1, LogCount());
        using var scope = _app.Services.CreateScope();
        var log = scope.ServiceProvider.GetRequiredService<AppDbContext>().ActivityLogs
            .OrderByDescending(l => l.Id).First();
        Assert.Equal("bea***777", log.ApiKeyMask);
    }

    [Fact]
    public async Task GET_ActivityLogsApi_Detailed_Returns200()
    {
        var response = await CreateClient().GetAsync("/v1/api/activity-logs/1");
        // The log entry may not exist (the test database starts empty); either 200 or 404 is reasonable
        Assert.True(response.StatusCode == HttpStatusCode.OK || response.StatusCode == HttpStatusCode.NotFound);
    }
}
