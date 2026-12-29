using System.Net.Http.Headers;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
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
/// R3 (HI07, rules 40-43): the settings endpoint — defaults, whole-object replacement and the
/// CI15-005 validation rules.
/// </summary>
public class SettingsControllerTests : IDisposable
{
    private readonly TestSqliteDatabase _sqlite = new();
    private readonly WebApplication _app;
    private readonly string _baseUrl;

    public SettingsControllerTests()
    {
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

    private async Task<(int Status, JsonElement Root)> CallAsync(HttpMethod method, string path, object? body = null)
    {
        using var client = new HttpClient { BaseAddress = new Uri(_baseUrl) };
        client.DefaultRequestHeaders.Add("X-API-Key", "your-api-key-here");
        using var request = new HttpRequestMessage(method, path);
        if (body != null)
        {
            request.Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        }
        var response = await client.SendAsync(request);
        var text = await response.Content.ReadAsStringAsync();
        return ((int)response.StatusCode, JsonDocument.Parse(text).RootElement.Clone());
    }

    private static int[] Tiers(JsonElement root) =>
        root.GetProperty("data").GetProperty("cert_expiring_thresholds").EnumerateArray().Select(x => x.GetInt32()).ToArray();

    [Fact]
    public async Task Get_ReturnsDefaultValues()
    {
        var (status, root) = await CallAsync(HttpMethod.Get, "/v1/api/settings");
        Assert.Equal(200, status);
        Assert.Equal("SUCCESS", root.GetProperty("code").GetString());
        Assert.Equal(90, root.GetProperty("data").GetProperty("log_retention_days").GetInt32());
        Assert.Equal(new[] { 30, 14, 7 }, Tiers(root));
    }

    [Fact]
    public async Task Put_ReplacesWholeObject_AndRoundTrips()
    {
        var (status, _) = await CallAsync(HttpMethod.Put, "/v1/api/settings",
            new { log_retention_days = 0, cert_expiring_thresholds = new[] { 60, 30, 10 } });
        Assert.Equal(200, status);
        var (_, root) = await CallAsync(HttpMethod.Get, "/v1/api/settings");
        Assert.Equal(0, root.GetProperty("data").GetProperty("log_retention_days").GetInt32());
        Assert.Equal(new[] { 60, 30, 10 }, Tiers(root));
    }

    [Fact]
    public async Task Put_NegativeRetention_IsRejected()
    {
        var (status, root) = await CallAsync(HttpMethod.Put, "/v1/api/settings",
            new { log_retention_days = -1, cert_expiring_thresholds = new[] { 30, 14, 7 } });
        Assert.Equal(400, status);
        Assert.StartsWith("[RCODE:LOG_RETENTION_INVALID]", root.GetProperty("message").GetString());
        Assert.Equal("log_retention_days", root.GetProperty("data").GetProperty("field").GetString());
    }

    [Fact]
    public async Task Put_MissingRetention_IsRejected()
    {
        var (status, root) = await CallAsync(HttpMethod.Put, "/v1/api/settings",
            new { cert_expiring_thresholds = new[] { 30, 14, 7 } });
        Assert.Equal(400, status);
        Assert.StartsWith("[RCODE:FIELD_REQUIRED]", root.GetProperty("message").GetString());
        Assert.Equal("log_retention_days", root.GetProperty("data").GetProperty("field").GetString());
    }

    [Theory]
    [InlineData(false)] // two tiers only
    [InlineData(true)]  // not strictly descending
    public async Task Put_BadThresholds_AreRejected(bool ascending)
    {
        var tiers = ascending ? new[] { 10, 30, 60 } : new[] { 30, 10 };
        var (status, root) = await CallAsync(HttpMethod.Put, "/v1/api/settings",
            new { log_retention_days = 90, cert_expiring_thresholds = tiers });
        Assert.Equal(400, status);
        Assert.StartsWith("[RCODE:CERT_EXPIRING_THRESHOLDS_INVALID]", root.GetProperty("message").GetString());
        Assert.Equal("cert_expiring_thresholds", root.GetProperty("data").GetProperty("field").GetString());
    }

    public void Dispose()
    {
        try { _app.StopAsync(CancellationToken.None).GetAwaiter().GetResult(); } catch { }
        _sqlite.Dispose();
    }
}
