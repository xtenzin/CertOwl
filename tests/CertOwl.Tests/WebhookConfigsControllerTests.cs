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
/// R3 (HI08, rules 43-44, CI15-008): webhook configuration CRUD — the signing secret is stored
/// encrypted and returned in plaintext for editing; an empty secret on update keeps the current one.
/// </summary>
public class WebhookConfigsControllerTests : IDisposable
{
    private readonly TestSqliteDatabase _sqlite = new();
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly WebApplication _app;
    private readonly string _baseUrl;

    public WebhookConfigsControllerTests()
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

    [Fact]
    public async Task Create_EncryptsSecretAtRest_ReturnsPlaintext()
    {
        var (status, root) = await CallAsync(HttpMethod.Post, "/v1/api/webhook-configs",
            new { name = "hook", url = "https://example.com/hook", events = new[] { "DDNS_UPDATED" }, secret = "s3cret", enabled = true });
        Assert.Equal(201, status);
        var data = root.GetProperty("data");
        Assert.Equal("s3cret", data.GetProperty("secret").GetString()); // CI15-008: editing sees the plaintext

        using var db = new AppDbContext(_options);
        var row = await db.WebhookConfigs.SingleAsync();
        Assert.StartsWith("v1.", row.Secret); // rule 44: the stored form is the encrypted one
        Assert.NotEqual("s3cret", row.Secret);
        Assert.Equal("[\"DDNS_UPDATED\"]", row.Events);
        Assert.True(row.Enabled);
    }

    [Fact]
    public async Task Create_EmptySecret_StoredAsEmpty()
    {
        var (status, _) = await CallAsync(HttpMethod.Post, "/v1/api/webhook-configs",
            new { name = "unsigned", url = "https://example.com/hook", secret = "" });
        Assert.Equal(201, status);
        using var db = new AppDbContext(_options);
        Assert.Equal(string.Empty, (await db.WebhookConfigs.SingleAsync()).Secret);
    }

    [Fact]
    public async Task Update_EmptySecret_KeepsCurrentSecret()
    {
        var (_, created) = await CallAsync(HttpMethod.Post, "/v1/api/webhook-configs",
            new { name = "hook", url = "https://example.com/one", secret = "old-secret" });
        var id = created.GetProperty("data").GetProperty("id").GetInt32();
        using (var db = new AppDbContext(_options))
        {
            Assert.StartsWith("v1.", (await db.WebhookConfigs.SingleAsync()).Secret);
        }

        var (status, root) = await CallAsync(HttpMethod.Put, "/v1/api/webhook-configs/" + id,
            new { name = "hook", url = "https://example.com/two", secret = "" });
        Assert.Equal(200, status);
        Assert.Equal("old-secret", root.GetProperty("data").GetProperty("secret").GetString());
        using var db2 = new AppDbContext(_options);
        var row = await db2.WebhookConfigs.SingleAsync();
        Assert.Equal("https://example.com/two", row.Url);
        Assert.StartsWith("v1.", row.Secret); // untouched: still the encrypted old secret
    }

    [Fact]
    public async Task Update_NewSecret_ReEncrypts()
    {
        var (_, created) = await CallAsync(HttpMethod.Post, "/v1/api/webhook-configs",
            new { name = "hook", url = "https://example.com/one", secret = "old-secret" });
        var id = created.GetProperty("data").GetProperty("id").GetInt32();
        var (status, root) = await CallAsync(HttpMethod.Put, "/v1/api/webhook-configs/" + id,
            new { name = "hook", url = "https://example.com/one", secret = "new-secret" });
        Assert.Equal(200, status);
        Assert.Equal("new-secret", root.GetProperty("data").GetProperty("secret").GetString());
        using var db2 = new AppDbContext(_options);
        var updated = await db2.WebhookConfigs.SingleAsync();
        Assert.StartsWith("v1.", updated.Secret);
        Assert.Equal("new-secret", TestCredentialKey.Cipher.Decrypt(updated.Secret));
    }

    [Fact]
    public async Task Get_Missing_ReturnsNotFoundCode()
    {
        var (status, root) = await CallAsync(HttpMethod.Get, "/v1/api/webhook-configs/999");
        Assert.Equal(404, status);
        Assert.StartsWith("[RCODE:WEBHOOK_CONFIG_NOT_FOUND]", root.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Create_MissingName_IsRejected()
    {
        var (status, root) = await CallAsync(HttpMethod.Post, "/v1/api/webhook-configs",
            new { name = "", url = "https://example.com/hook" });
        Assert.Equal(400, status);
        Assert.StartsWith("[RCODE:FIELD_REQUIRED]", root.GetProperty("message").GetString());
        Assert.Equal("name", root.GetProperty("data").GetProperty("field").GetString());
    }

    [Fact]
    public async Task List_OrdersByIdDescending_ThenDeleteWorks()
    {
        await CallAsync(HttpMethod.Post, "/v1/api/webhook-configs", new { name = "one", url = "https://example.com/1" });
        await CallAsync(HttpMethod.Post, "/v1/api/webhook-configs", new { name = "two", url = "https://example.com/2" });

        var (_, root) = await CallAsync(HttpMethod.Get, "/v1/api/webhook-configs");
        var items = root.GetProperty("data").GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, root.GetProperty("data").GetProperty("total").GetInt32());
        Assert.True(items[0].GetProperty("id").GetInt32() > items[1].GetProperty("id").GetInt32());

        var firstId = items[0].GetProperty("id").GetInt32();
        var (delStatus, _) = await CallAsync(HttpMethod.Delete, "/v1/api/webhook-configs/" + firstId);
        Assert.Equal(200, delStatus);
        var (_, after) = await CallAsync(HttpMethod.Get, "/v1/api/webhook-configs");
        Assert.Equal(1, after.GetProperty("data").GetProperty("total").GetInt32());
        var (missing, _) = await CallAsync(HttpMethod.Get, "/v1/api/webhook-configs/" + firstId);
        Assert.Equal(404, missing);
    }

    [Fact]
    public async Task Create_UrlNotAbsoluteHttp_IsRejected()
    {
        var (status, root) = await CallAsync(HttpMethod.Post, "/v1/api/webhook-configs",
            new { name = "bad", url = "not-a-url" });
        Assert.Equal(400, status);
        Assert.StartsWith("[RCODE:WEBHOOK_URL_INVALID]", root.GetProperty("message").GetString());
        Assert.Equal("url", root.GetProperty("data").GetProperty("field").GetString());
    }

    [Fact]
    public async Task Update_UrlWithNonHttpScheme_IsRejected()
    {
        var (_, created) = await CallAsync(HttpMethod.Post, "/v1/api/webhook-configs",
            new { name = "ok", url = "https://example.com/hook" });
        var id = created.GetProperty("data").GetProperty("id").GetInt32();
        var (status, root) = await CallAsync(HttpMethod.Put, "/v1/api/webhook-configs/" + id,
            new { name = "ok", url = "ftp://example.com/hook" });
        Assert.Equal(400, status);
        Assert.StartsWith("[RCODE:WEBHOOK_URL_INVALID]", root.GetProperty("message").GetString());
    }

    public void Dispose()
    {
        try { _app.StopAsync(CancellationToken.None).GetAwaiter().GetResult(); } catch { }
        _sqlite.Dispose();
    }
}
