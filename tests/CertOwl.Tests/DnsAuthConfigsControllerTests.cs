using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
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
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CertOwl.Tests;

public class DnsAuthConfigsControllerTests : IDisposable
{
    private readonly TestSqliteDatabase _sqlite = new();
    private readonly WebApplication _app;
    private readonly HttpClient _client;
    private readonly string _baseUrl;

    public DnsAuthConfigsControllerTests()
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
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string> { ["Security:CredentialKey"] = TestCredentialKey.Base64 });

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

    private HttpClient CreateClient(string apiKey = "test-key")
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
        var json = """{"provider_type":"Aliyun","access_key_id":"AK123","access_key_secret":"SK456","name":"测试配置"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/dns-auth-configs", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.True(response.StatusCode == HttpStatusCode.Created || response.StatusCode == HttpStatusCode.OK);
    }

    [Fact]
    public async Task POST_CreateMissingField_Returns400()
    {
        var json = """{"provider_type":"","access_key_id":"","access_key_secret":"","name":""}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/dns-auth-configs", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    [Fact]
    public async Task GET_List_Returns200()
    {
        var response = await CreateClient("your-api-key-here").GetAsync("/v1/api/dns-auth-configs");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GET_GetById_NotFound_Returns404()
    {
        var response = await CreateClient("your-api-key-here").GetAsync("/v1/api/dns-auth-configs/99999");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task PUT_Update_Returns200()
    {
        // First create
        var createJson = """{"provider_type":"Aliyun","access_key_id":"AK999","access_key_secret":"SK999","name":"测试配置"}""";
        var createResp = await CreateClient("your-api-key-here").PostAsync("/v1/api/dns-auth-configs", new StringContent(createJson, Encoding.UTF8, "application/json"));
        var createBody = await createResp.Content.ReadAsStringAsync();
        var createDoc = JsonDocument.Parse(createBody);
        var data = createDoc.RootElement.GetProperty("data");
        var id = data.TryGetProperty("Id", out var idProp) ? idProp.GetInt32() : data.TryGetProperty("id", out var idLower) ? idLower.GetInt32() : 0;
        if (id == 0) throw new Exception($"Create response body: {createBody}");

        // Then update
        var updateJson = """{"provider_type":"AliyunUpdated","access_key_id":"AK999Updated","access_key_secret":"SK999Updated","name":"测试配置更新"}""";
        var updateResp = await CreateClient("your-api-key-here").PutAsync($"/v1/api/dns-auth-configs/{id}", new StringContent(updateJson, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
    }

    [Fact]
    public async Task DELETE_Delete_Returns200()
    {
        // First create
        var createJson = """{"provider_type":"TencentCloud","access_key_id":"AK888","access_key_secret":"SK888","name":"测试配置"}""";
        var createResp = await CreateClient("your-api-key-here").PostAsync("/v1/api/dns-auth-configs", new StringContent(createJson, Encoding.UTF8, "application/json"));
        var createBody = await createResp.Content.ReadAsStringAsync();
        var createDoc = JsonDocument.Parse(createBody);
        var data = createDoc.RootElement.GetProperty("data");
        var id = data.TryGetProperty("Id", out var idProp2) ? idProp2.GetInt32() : data.TryGetProperty("id", out var idLower2) ? idLower2.GetInt32() : 0;
        if (id == 0) throw new Exception($"Create response body: {createBody}");

        // Then delete
        var deleteResp = await CreateClient("your-api-key-here").DeleteAsync($"/v1/api/dns-auth-configs/{id}");
        Assert.Equal(HttpStatusCode.OK, deleteResp.StatusCode);
    }

    // R1: POST huaweicloud without Region -> 400
    [Fact]
    public async Task POST_HuaweiCloud_NoRegion_Returns400()
    {
        var json = """{"provider_type":"huaweicloud","access_key_id":"AK123","access_key_secret":"SK456"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/dns-auth-configs", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var doc = JsonDocument.Parse(body);
        Assert.Equal(400, doc.RootElement.GetProperty("code").GetInt32());
        var msg = doc.RootElement.GetProperty("message").GetString();
        Assert.Contains("region is required", msg);
        Assert.StartsWith("[RCODE:REGION_REQUIRED_HUAWEI]", msg);
        Assert.Equal("region", doc.RootElement.GetProperty("data").GetProperty("field").GetString());
    }

    // R2: POST huaweicloud with Region (leading/trailing spaces) -> 201, Trim takes effect
    [Fact]
    public async Task POST_HuaweiCloud_WithRegion_Returns201()
    {
        var json = """{"provider_type":"huaweicloud","access_key_id":"AK123","access_key_secret":"SK456","name":"测试配置","region":" cn-north-4 "}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/dns-auth-configs", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.True(response.StatusCode == HttpStatusCode.Created || response.StatusCode == HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");
        var region = data.TryGetProperty("Region", out var r1) ? r1.GetString() : data.TryGetProperty("region", out var r2) ? r2.GetString() : null;
        Assert.Equal("cn-north-4", region);
    }

    // R3: POST aliyun without Region -> 201, Region is an empty string
    [Fact]
    public async Task POST_Aliyun_NoRegion_Returns201()
    {
        var json = """{"provider_type":"Aliyun","access_key_id":"AK999","access_key_secret":"SK999","name":"测试配置"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/dns-auth-configs", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.True(response.StatusCode == HttpStatusCode.Created || response.StatusCode == HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");
        var region = data.TryGetProperty("Region", out var r1) ? r1.GetString() : data.TryGetProperty("region", out var r2) ? r2.GetString() : null;
        Assert.Equal(string.Empty, region);
    }

    // R4: PUT changing an existing config's Region from empty to cn-east-2 -> 200 and the read-back matches
    [Fact]
    public async Task PUT_UpdateRegion_Returns200()
    {
        // First create with region (huaweicloud requires it)
        var createJson = """{"provider_type":"huaweicloud","access_key_id":"AK777","access_key_secret":"SK777","name":"测试配置","region":"cn-north-1"}""";
        var createResp = await CreateClient("your-api-key-here").PostAsync("/v1/api/dns-auth-configs", new StringContent(createJson, Encoding.UTF8, "application/json"));
        var createBody = await createResp.Content.ReadAsStringAsync();
        var createDoc = JsonDocument.Parse(createBody);
        var data = createDoc.RootElement.GetProperty("data");
        var id = data.TryGetProperty("Id", out var idProp3) ? idProp3.GetInt32() : data.TryGetProperty("id", out var idLower3) ? idLower3.GetInt32() : 0;
        if (id == 0) throw new Exception($"Create response body: {createBody}");

        // Then update region
        var updateJson = """{"provider_type":"huaweicloud","access_key_id":"AK777","access_key_secret":"SK777","name":"测试配置","region":"cn-east-2"}""";
        var updateResp = await CreateClient("your-api-key-here").PutAsync($"/v1/api/dns-auth-configs/{id}", new StringContent(updateJson, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, updateResp.StatusCode);
        var updateBody = await updateResp.Content.ReadAsStringAsync();
        var updateDoc = JsonDocument.Parse(updateBody);
        var updateData = updateDoc.RootElement.GetProperty("data");
        var region = updateData.TryGetProperty("Region", out var r3) ? r3.GetString() : updateData.TryGetProperty("region", out var r4) ? r4.GetString() : null;
        Assert.Equal("cn-east-2", region);
    }

    // E1: POST with name -> 201 and data.name is correct
    [Fact]
    public async Task POST_CreateWithValidName_Returns201()
    {
        var json = """{"provider_type":"Aliyun","access_key_id":"AK123","access_key_secret":"SK456","name":"生产主域-华为"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/dns-auth-configs", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.True(response.StatusCode == HttpStatusCode.Created || response.StatusCode == HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");
        var name = data.TryGetProperty("Name", out var n1) ? n1.GetString() : data.TryGetProperty("name", out var n2) ? n2.GetString() : null;
        Assert.Equal("生产主域-华为", name);
    }

    // E2: POST without name -> 400 containing name is required
    [Fact]
    public async Task POST_CreateMissingName_Returns400()
    {
        var json = """{"provider_type":"Aliyun","access_key_id":"AK123","access_key_secret":"SK456","name":""}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/dns-auth-configs", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var doc = JsonDocument.Parse(body);
        Assert.Equal(400, doc.RootElement.GetProperty("code").GetInt32());
        var msg = doc.RootElement.GetProperty("message").GetString();
        Assert.Contains("name is required", msg);
        Assert.StartsWith("[RCODE:FIELD_REQUIRED]", msg);
        Assert.Equal("name", doc.RootElement.GetProperty("data").GetProperty("field").GetString());
    }

    // G1: after a POST create, the response's data.accessKeySecret is in masked form
    [Fact]
    public async Task POST_Create_ReturnsMaskedSecret()
    {
        var json = """{"provider_type":"Aliyun","access_key_id":"AK123","access_key_secret":"MySuperSecretKeyValue1234","name":"G1测试"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/dns-auth-configs", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.True(response.StatusCode == HttpStatusCode.Created || response.StatusCode == HttpStatusCode.OK);
        var body = await response.Content.ReadAsStringAsync();
        var doc = JsonDocument.Parse(body);
        var data = doc.RootElement.GetProperty("data");
        var secret = data.TryGetProperty("AccessKeySecret", out var s1) ? s1.GetString() : data.TryGetProperty("access_key_secret", out var s2) ? s2.GetString() : null;
        Assert.NotNull(secret);
        Assert.Contains("****", secret);
        Assert.DoesNotContain("MySuperSecretKeyValue1234", secret);
    }

    // G2: PUT submits a masked string -> the secret stored in the database stays the original value
    [Fact]
    public async Task PUT_UpdateWithMaskedSecret_PreservesOriginal()
    {
        var originalSecret = "OriginalSecretValue123456";
        var createJson = "{\"provider_type\":\"Aliyun\",\"access_key_id\":\"AK001\",\"access_key_secret\":\"" + originalSecret + "\",\"name\":\"G2测试\"}";
        var createResp = await CreateClient("your-api-key-here").PostAsync("/v1/api/dns-auth-configs", new StringContent(createJson, Encoding.UTF8, "application/json"));
        var createBody = await createResp.Content.ReadAsStringAsync();
        var createDoc = JsonDocument.Parse(createBody);
        var data = createDoc.RootElement.GetProperty("data");
        var id = data.TryGetProperty("Id", out var idG2) ? idG2.GetInt32() : data.TryGetProperty("id", out var idG2b) ? idG2b.GetInt32() : 0;
        if (id == 0) throw new Exception($"Create response: {createBody}");

        // PUT with masked secret
        var maskedPutJson = """{"provider_type":"Aliyun","access_key_id":"AK001Updated","access_key_secret":"Orig****e1234","name":"G2测试更新"}""";
        var putResp = await CreateClient("your-api-key-here").PutAsync($"/v1/api/dns-auth-configs/{id}", new StringContent(maskedPutJson, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, putResp.StatusCode);

        // Direct DB check: the secret is stored encrypted; decrypting it must yield the original value
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var entity = await db.DnsAuthConfigs.FindAsync(id);
            Assert.NotNull(entity);
            Assert.Equal(originalSecret, TestCredentialKey.Cipher.Decrypt(entity.AccessKeySecret));
        }
    }

    // G3: PUT submits a new plaintext secret -> it is updated to the new value
    [Fact]
    public async Task PUT_UpdateWithNewSecret_UpdatesToNewValue()
    {
        var createJson = """{"provider_type":"Aliyun","access_key_id":"AK002","access_key_secret":"OldSecret1234567890","name":"G3测试"}""";
        var createResp = await CreateClient("your-api-key-here").PostAsync("/v1/api/dns-auth-configs", new StringContent(createJson, Encoding.UTF8, "application/json"));
        var createBody = await createResp.Content.ReadAsStringAsync();
        var createDoc = JsonDocument.Parse(createBody);
        var data = createDoc.RootElement.GetProperty("data");
        var id = data.TryGetProperty("Id", out var idG3) ? idG3.GetInt32() : data.TryGetProperty("id", out var idG3b) ? idG3b.GetInt32() : 0;
        if (id == 0) throw new Exception($"Create response: {createBody}");

        var newSecret = "BrandNewSecret1234567890";
        var putJson = "{\"provider_type\":\"Aliyun\",\"access_key_id\":\"AK002\",\"access_key_secret\":\"" + newSecret + "\",\"name\":\"G3测试\"}";
        var putResp = await CreateClient("your-api-key-here").PutAsync($"/v1/api/dns-auth-configs/{id}", new StringContent(putJson, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, putResp.StatusCode);

        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var entity = await db.DnsAuthConfigs.FindAsync(id);
            Assert.NotNull(entity);
            Assert.Equal(newSecret, TestCredentialKey.Cipher.Decrypt(entity.AccessKeySecret));
        }
    }

    // HI01-005 revision: a config still referenced by a domain must not be deleted.
    [Fact]
    public async Task DELETE_ReferencedByDomain_Returns400()
    {
        int id;
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var config = new DnsAuthConfig
            {
                Name = "域名引用配置",
                ProviderType = "Aliyun",
                AccessKeyId = "AK-REF",
                AccessKeySecret = TestCredentialKey.Cipher.Encrypt("SK-REF"),
            };
            db.DnsAuthConfigs.Add(config);
            await db.SaveChangesAsync();
            db.Domains.Add(new Domain { Name = "ref.example.com", Type = "Single", DnsAuthConfigId = config.Id });
            await db.SaveChangesAsync();
            id = config.Id;
        }
        var response = await CreateClient("your-api-key-here").DeleteAsync($"/v1/api/dns-auth-configs/{id}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.StartsWith("[RCODE:DNS_CONFIG_IN_USE]", doc.RootElement.GetProperty("message").GetString());
    }

    // HI01-005 revision: a config still referenced by a DDNS record must not be deleted.
    [Fact]
    public async Task DELETE_ReferencedByDdnsRecord_Returns400()
    {
        int id;
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var config = new DnsAuthConfig
            {
                Name = "DDNS引用配置",
                ProviderType = "Aliyun",
                AccessKeyId = "AK-REF",
                AccessKeySecret = TestCredentialKey.Cipher.Encrypt("SK-REF"),
            };
            db.DnsAuthConfigs.Add(config);
            await db.SaveChangesAsync();
            db.DdnsRecords.Add(new DdnsRecord { Domain = "ref-ddns.example.com", DnsAuthConfigId = config.Id, IpSourceId = 1 });
            await db.SaveChangesAsync();
            id = config.Id;
        }
        var response = await CreateClient("your-api-key-here").DeleteAsync($"/v1/api/dns-auth-configs/{id}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.StartsWith("[RCODE:DNS_CONFIG_IN_USE]", doc.RootElement.GetProperty("message").GetString());
    }
}
