using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CertOwl.CertsIssuers.LetsEncrypt;
using CertOwl.CloudPlatforms.HuaweiCloud;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Middleware;
using CertOwl.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.InMemory;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CertOwl.Tests;

public class DomainsControllerTests : IDisposable
{
    private readonly TestSqliteDatabase _sqlite = new();
    private readonly WebApplication _app;
    private readonly HttpClient _client;
    private readonly string _baseUrl;

    public DomainsControllerTests()
    {
        var port = FindAvailablePort();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = new string[] { },
            ContentRootPath = AppContext.BaseDirectory,
            ApplicationName = "CertOwl"
        });

        // Configure API key for tests
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string>
        {
            ["ApiKey:Keys"] = "your-api-key-here"
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string> { ["Security:CredentialKey"] = "AAECAwQFBgcICQoLDA0ODw==" });

        // SQLite database for tests
        builder.Services.AddDbContext<AppDbContext>(options =>
            options.UseSqlite(_sqlite.ConnString));

        // Controllers and Razor Pages
        builder.Services.AddControllers()
            .AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower);
        builder.Services.AddUnifiedApiErrors();
        builder.Services.AddSingleton<ISecretCipher, SecretCipher>();
        builder.Services.AddRazorPages();

        // API KEY authentication middleware
        builder.Services.AddSingleton<ILogger<ApiKeyAuthenticationMiddleware>, NullLogger<ApiKeyAuthenticationMiddleware>>();
        builder.Services.AddLetsEncryptIssuers();
        builder.Services.AddScoped<CertOwl.Services.IssuanceService>();
        builder.Services.AddScoped<CertOwl.Services.CertificateService>();
        builder.Services.AddRecordingWebhookNotifier();
        builder.Services.AddScoped<CertOwl.Core.Abstractions.IScmClient, CertOwl.CloudPlatforms.HuaweiCloud.HuaweiCloudScmClient>();
        builder.Services.AddScoped<IPlatformRegistry>(sp =>
        {
            var components = new List<IProviderComponent> { sp.GetRequiredService<IScmClient>() };
            components.AddRange(sp.GetServices<IProviderComponent>());
            return new PlatformRegistry(components);
        });
        builder.Services.AddScoped<CertOwl.Services.CertificateSyncService>();

        var app = builder.Build();

        // Migrate and create the database on startup
        using (var scope = app.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            dbContext.Database.Migrate();
        }

        app.UseMiddleware<ApiKeyAuthenticationMiddleware>();

        app.MapGet("/", () => "Hello World!");

        app.MapRazorPages();
        app.MapControllers();

        _app = app;
        _baseUrl = $"http://localhost:{port}/";
        app.Urls.Add(_baseUrl);
        app.StartAsync(CancellationToken.None).GetAwaiter().GetResult();

        // Seed a DnsAuthConfig so domain CRUD tests have a valid reference
        using (var scope = _app.Services.CreateScope())
        {
            var seedDb = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            if (!seedDb.DnsAuthConfigs.Any())
            {
                seedDb.DnsAuthConfigs.Add(new DnsAuthConfig
                {
                    ProviderType = "HuaweiCloud",
                    AccessKeyId = "test-access-key",
                    AccessKeySecret = "test-secret",
                    Name = "测试配置",
                    CreatedAt = DateTime.UtcNow,
                    UpdatedAt = DateTime.UtcNow
                });
                seedDb.SaveChanges();
            }
        }

        _client = new HttpClient { BaseAddress = new Uri(_baseUrl) };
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

    private HttpClient CreateClient(string apiKey = "your-api-key-here")
    {
        var client = new HttpClient { BaseAddress = new Uri(_baseUrl) };
        client.DefaultRequestHeaders.Add("X-API-Key", apiKey);
        return client;
    }

    public void Dispose()
    {
        _sqlite.Dispose();
        _client?.Dispose();
        try { _app?.StopAsync(CancellationToken.None).GetAwaiter().GetResult(); } catch { }
    }

    [Fact]
    public async Task POST_CreateValid_Returns201()
    {
        // First create a DNS auth config so domain creation has a valid reference
        var dnsJson = """{"provider_type":"HuaweiCloud","access_key_id":"AK123","access_key_secret":"SK456","region":"cn-north-4","name":"测试配置"}""";
        var dnsResp = await CreateClient("your-api-key-here").PostAsync("/v1/api/dns-auth-configs", new StringContent(dnsJson, Encoding.UTF8, "application/json"));
        var dnsBody = await dnsResp.Content.ReadAsStringAsync();
        var dnsDoc = JsonDocument.Parse(dnsBody);
        var dnsData = dnsDoc.RootElement.GetProperty("data");
        var dnsId = dnsData.TryGetProperty("Id", out var d1) ? d1.GetInt32() : dnsData.TryGetProperty("id", out var d2) ? d2.GetInt32() : 0;

        var json = $$"""{"name":"example.com","type":"Single","dns_auth_config_id":{{dnsId}}}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/Domains", new StringContent(json, System.Text.Encoding.UTF8, "application/json"));
        Assert.True(response.StatusCode == HttpStatusCode.Created || response.StatusCode == HttpStatusCode.OK);
    }

    [Fact]
    public async Task POST_CreateMissingField_Returns400()
    {
        // Creating with a missing required field returns 400
        var json = """{"name":"","type":"","dns_auth_config_id":0}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/Domains", new StringContent(json, System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task POST_CreateEmptyBody_ReturnsUnifiedFieldRequired()
    {
        // Properties absent from the body fail [ApiController] implicit-required binding; the
        // unified error convention must convert that into the P1-08 shape with data.field
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/Domains", new StringContent("{}", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(400, doc.RootElement.GetProperty("code").GetInt32());
        Assert.StartsWith("[RCODE:FIELD_REQUIRED]", doc.RootElement.GetProperty("message").GetString());
        var field = doc.RootElement.GetProperty("data").GetProperty("field").GetString();
        Assert.Contains(field, new[] { "name", "type", "dns_auth_config_id" });
    }

    [Fact]
    public async Task POST_CreateMalformedBody_ReturnsUnifiedBodyMalformed()
    {
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/Domains", new StringContent("not-json{{{", Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(400, doc.RootElement.GetProperty("code").GetInt32());
        Assert.StartsWith("[RCODE:BODY_MALFORMED]", doc.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task POST_Create_OmittedIssuer_DefaultsToProduction()
    {
        // Rule 39: the issuer choice is per domain; an omitted value falls back to the first
        // registered issuer, which is the production Let's Encrypt directory.
        var dnsId = await CreateIssuerTestDnsConfigAsync();
        var json = $$"""{"name":"default-issuer.com","type":"Single","dns_auth_config_id":{{dnsId}}}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/Domains", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.True(response.StatusCode == HttpStatusCode.Created || response.StatusCode == HttpStatusCode.OK);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("letsencrypt-prod", doc.RootElement.GetProperty("data").GetProperty("issuer").GetString());
    }

    [Fact]
    public async Task POST_Create_ExplicitTestIssuer_IsAccepted()
    {
        var dnsId = await CreateIssuerTestDnsConfigAsync();
        var json = $$"""{"name":"test-issuer.com","type":"Single","dns_auth_config_id":{{dnsId}},"issuer":"letsencrypt-test"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/Domains", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.True(response.StatusCode == HttpStatusCode.Created || response.StatusCode == HttpStatusCode.OK);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("letsencrypt-test", doc.RootElement.GetProperty("data").GetProperty("issuer").GetString());
    }

    [Fact]
    public async Task POST_Create_UnknownIssuer_Returns400()
    {
        var dnsId = await CreateIssuerTestDnsConfigAsync();
        var json = $$"""{"name":"bad-issuer.com","type":"Single","dns_auth_config_id":{{dnsId}},"issuer":"some-other-ca"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/Domains", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal(400, doc.RootElement.GetProperty("code").GetInt32());
        Assert.StartsWith("[RCODE:PROVIDER_UNSUPPORTED]", doc.RootElement.GetProperty("message").GetString());
        Assert.Equal("issuer", doc.RootElement.GetProperty("data").GetProperty("field").GetString());
    }

    [Fact]
    public async Task PUT_Update_Issuer_SwitchesAndPersistsWhenOmitted()
    {
        var dnsId = await CreateIssuerTestDnsConfigAsync();

        var createJson = $$"""{"name":"issuer-switch.com","type":"Single","dns_auth_config_id":{{dnsId}}}""";
        var createResp = await CreateClient("your-api-key-here").PostAsync("/v1/api/Domains", new StringContent(createJson, Encoding.UTF8, "application/json"));
        var createDoc = JsonDocument.Parse(await createResp.Content.ReadAsStringAsync());
        var data = createDoc.RootElement.GetProperty("data");
        var id = data.TryGetProperty("Id", out var idProp) ? idProp.GetInt32() : data.TryGetProperty("id", out var idLower) ? idLower.GetInt32() : 0;
        Assert.NotEqual(0, id);

        // An explicit issuer switches the choice.
        var switchJson = $$"""{"name":"issuer-switch.com","type":"Single","dns_auth_config_id":{{dnsId}},"issuer":"letsencrypt-test"}""";
        var switchResp = await CreateClient("your-api-key-here").PutAsync($"/v1/api/Domains/{id}", new StringContent(switchJson, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, switchResp.StatusCode);
        var switchDoc = JsonDocument.Parse(await switchResp.Content.ReadAsStringAsync());
        Assert.Equal("letsencrypt-test", switchDoc.RootElement.GetProperty("data").GetProperty("issuer").GetString());

        // Omitting the issuer keeps the current choice (old clients never send the field).
        var keepJson = $$"""{"name":"issuer-switch.com","type":"Single","dns_auth_config_id":{{dnsId}}}""";
        var keepResp = await CreateClient("your-api-key-here").PutAsync($"/v1/api/Domains/{id}", new StringContent(keepJson, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, keepResp.StatusCode);
        var keepDoc = JsonDocument.Parse(await keepResp.Content.ReadAsStringAsync());
        Assert.Equal("letsencrypt-test", keepDoc.RootElement.GetProperty("data").GetProperty("issuer").GetString());
    }

    private async Task<int> CreateIssuerTestDnsConfigAsync()
    {
        var dnsJson = """{"provider_type":"HuaweiCloud","access_key_id":"AK123","access_key_secret":"SK456","region":"cn-north-4","name":"签发方测试"}""";
        var dnsResp = await CreateClient("your-api-key-here").PostAsync("/v1/api/dns-auth-configs", new StringContent(dnsJson, Encoding.UTF8, "application/json"));
        var dnsBody = await dnsResp.Content.ReadAsStringAsync();
        Assert.True(dnsResp.StatusCode == HttpStatusCode.OK || dnsResp.StatusCode == HttpStatusCode.Created, dnsBody);
        var dnsDoc = JsonDocument.Parse(dnsBody);
        var dnsData = dnsDoc.RootElement.GetProperty("data");
        return dnsData.TryGetProperty("Id", out var d1) ? d1.GetInt32() : dnsData.TryGetProperty("id", out var d2) ? d2.GetInt32() : 0;
    }

    [Fact]
    public async Task GET_List_Returns200()
    {
        // Fetching the list returns 200
        var response = await CreateClient("your-api-key-here").GetAsync("/v1/api/Domains");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GET_GetById_NotFound_Returns404()
    {
        var response = await CreateClient("your-api-key-here").GetAsync("/v1/api/Domains/99999");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task PUT_Update_Returns200()
    {
        // First create a DNS auth config
        var dnsJson = """{"provider_type":"Aliyun","access_key_id":"AK999","access_key_secret":"SK999","name":"测试配置"}""";
        var dnsResp = await CreateClient("your-api-key-here").PostAsync("/v1/api/dns-auth-configs", new StringContent(dnsJson, Encoding.UTF8, "application/json"));
        var dnsBody = await dnsResp.Content.ReadAsStringAsync();
        var dnsDoc = JsonDocument.Parse(dnsBody);
        var dnsData = dnsDoc.RootElement.GetProperty("data");
        var dnsId = dnsData.TryGetProperty("Id", out var dd1) ? dd1.GetInt32() : dnsData.TryGetProperty("id", out var dd2) ? dd2.GetInt32() : 0;

        // Then create a domain with that dnsAuthConfigId
        var createJson = $$"""{"name":"test.com","type":"Single","dns_auth_config_id":{{dnsId}}}""";
        var createResp = await CreateClient("your-api-key-here").PostAsync("/v1/api/Domains", new StringContent(createJson, Encoding.UTF8, "application/json"));
        var createBody = await createResp.Content.ReadAsStringAsync();
        var createDoc = JsonDocument.Parse(createBody);
        var data = createDoc.RootElement.GetProperty("data");
        var id = data.TryGetProperty("Id", out var idProp) ? idProp.GetInt32() : data.TryGetProperty("id", out var idLower) ? idLower.GetInt32() : 0;
        if (id == 0) throw new Exception($"Create response body: {createBody}");

        // Then update
        var updateJson = $$"""{"name":"updated.com","type":"Wildcard","dns_auth_config_id":{{dnsId}}}""";
        var updateResp = await CreateClient("your-api-key-here").PutAsync($"/v1/api/Domains/{id}", new StringContent(updateJson, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
    }

    [Fact]
    public async Task DELETE_Delete_Returns200()
    {
        // First create a DNS auth config
        var dnsJson = """{"provider_type":"TencentCloud","access_key_id":"AK888","access_key_secret":"SK888","name":"测试配置"}""";
        var dnsResp = await CreateClient("your-api-key-here").PostAsync("/v1/api/dns-auth-configs", new StringContent(dnsJson, Encoding.UTF8, "application/json"));
        var dnsBody = await dnsResp.Content.ReadAsStringAsync();
        var dnsDoc = JsonDocument.Parse(dnsBody);
        var dnsData = dnsDoc.RootElement.GetProperty("data");
        var dnsId = dnsData.TryGetProperty("Id", out var dd3) ? dd3.GetInt32() : dnsData.TryGetProperty("id", out var dd4) ? dd4.GetInt32() : 0;

        // Then create a domain with that dnsAuthConfigId
        var createJson = $$"""{"name":"delete-me.com","type":"Single","dns_auth_config_id":{{dnsId}}}""";
        var createResp = await CreateClient("your-api-key-here").PostAsync("/v1/api/Domains", new StringContent(createJson, Encoding.UTF8, "application/json"));
        var createBody = await createResp.Content.ReadAsStringAsync();
        var createDoc = JsonDocument.Parse(createBody);
        var data = createDoc.RootElement.GetProperty("data");
        var id = data.TryGetProperty("Id", out var idProp2) ? idProp2.GetInt32() : data.TryGetProperty("id", out var idLower2) ? idLower2.GetInt32() : 0;
        if (id == 0) throw new Exception($"Create response body: {createBody}");

        // Then delete
        var deleteResp = await CreateClient("your-api-key-here").DeleteAsync($"/v1/api/Domains/{id}");
        Assert.Equal(HttpStatusCode.OK, deleteResp.StatusCode);
    }
}
