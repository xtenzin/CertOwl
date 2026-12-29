using System;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Middleware;
using CertOwl.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Http;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Configuration.Memory;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CertOwl.Tests;

/// <summary>
/// HTTP-level tests of the public IP source API (HI05): CRUD, the reference guard and the
/// on-the-spot test endpoint. The fetcher is faked, so no network access happens here.
/// </summary>
public class IpSourcesControllerTests : IDisposable
{
    private readonly TestSqliteDatabase _sqlite = new();
    private readonly DdnsServiceTests.FakeIpFetcher _fetcher = new();
    private readonly WebApplication _app;
    private readonly HttpClient _client;
    private readonly string _baseUrl;

    public IpSourcesControllerTests()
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
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string> { ["Security:CredentialKey"] = TestCredentialKey.Base64 });

        builder.Services.AddDbContext<AppDbContext>(options =>
            options.UseSqlite(_sqlite.ConnString));

        builder.Services.AddControllers()
            .AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower);
        builder.Services.AddUnifiedApiErrors();
        builder.Services.AddSingleton<ISecretCipher, SecretCipher>();
        builder.Services.AddSingleton<IIpFetcher>(_fetcher);
        builder.Services.AddSingleton<IIpSourceSnapshotStore, DbIpSourceSnapshotStore>();
        builder.Services.AddSingleton<IpSourceService>();
        builder.Services.AddRecordingWebhookNotifier();
        builder.Services.AddRazorPages();

        builder.Services.AddSingleton<ILogger<ApiKeyAuthenticationMiddleware>, NullLogger<ApiKeyAuthenticationMiddleware>>();

        var app = builder.Build();

        using (var scope = app.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            dbContext.Database.Migrate();
        }

        app.UseMiddleware<ApiKeyAuthenticationMiddleware>();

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

    // Seeds one IP source directly in the database; returns its id.
    private async Task<int> SeedSourceAsync(string name = "测试源", string family = "ipv4")
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var source = new PublicIpSource
        {
            Name = name,
            Provider = "url",
            ParseRule = "plain_ip",
            Url = "https://example.invalid/ip",
            AddressFamily = family,
        };
        db.PublicIpSources.Add(source);
        await db.SaveChangesAsync();
        return source.Id;
    }

    [Fact]
    public async Task POST_CreateValid_Returns201WithWireValues()
    {
        var json = """{"name":"测试源","provider":"url","parse_rule":"PLAIN_IP","url":"https://example.invalid/ip","address_family":"IPV4"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ip-sources", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("SUCCESS", doc.RootElement.GetProperty("code").GetString());
        var data = doc.RootElement.GetProperty("data");
        Assert.True(data.GetProperty("id").GetInt32() > 0);
        Assert.Equal("测试源", data.GetProperty("name").GetString());
        Assert.Equal("url", data.GetProperty("provider").GetString());
        Assert.Equal("PLAIN_IP", data.GetProperty("parse_rule").GetString());
        Assert.Equal("IPV4", data.GetProperty("address_family").GetString());
    }

    [Fact]
    public async Task POST_CreateMissingName_Returns400()
    {
        var json = """{"provider":"url","parse_rule":"PLAIN_IP","url":"https://example.invalid/ip","address_family":"IPV4"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ip-sources", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.StartsWith("[RCODE:FIELD_REQUIRED]", doc.RootElement.GetProperty("message").GetString());
        Assert.Equal("name", doc.RootElement.GetProperty("data").GetProperty("field").GetString());
    }

    [Fact]
    public async Task POST_CreateUnsupportedProvider_Returns400()
    {
        var json = """{"name":"源","provider":"dns","parse_rule":"PLAIN_IP","url":"https://example.invalid/ip","address_family":"IPV4"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ip-sources", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.StartsWith("[RCODE:PROVIDER_UNSUPPORTED]", doc.RootElement.GetProperty("message").GetString());
    }

    // The nullable enum fields must surface as required instead of silently binding to the first member.
    [Fact]
    public async Task POST_CreateMissingParseRule_Returns400()
    {
        var json = """{"name":"源","provider":"url","url":"https://example.invalid/ip","address_family":"IPV4"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ip-sources", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.StartsWith("[RCODE:FIELD_REQUIRED]", doc.RootElement.GetProperty("message").GetString());
        Assert.Equal("parse_rule", doc.RootElement.GetProperty("data").GetProperty("field").GetString());
    }

    [Fact]
    public async Task POST_CreateMissingAddressFamily_Returns400()
    {
        var json = """{"name":"源","provider":"url","parse_rule":"PLAIN_IP","url":"https://example.invalid/ip"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ip-sources", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.StartsWith("[RCODE:FIELD_REQUIRED]", doc.RootElement.GetProperty("message").GetString());
        Assert.Equal("address_family", doc.RootElement.GetProperty("data").GetProperty("field").GetString());
    }

    [Fact]
    public async Task GET_List_ReturnsAllItems()
    {
        await SeedSourceAsync("源一");
        await SeedSourceAsync("源二", family: "ipv6");
        var response = await CreateClient("your-api-key-here").GetAsync("/v1/api/ip-sources");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal(2, data.GetProperty("total").GetInt32());
        Assert.Equal(2, data.GetProperty("items").GetArrayLength());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("page").ValueKind);
        Assert.Equal(JsonValueKind.Null, data.GetProperty("page_size").ValueKind);
    }

    [Fact]
    public async Task GET_ById_Returns200()
    {
        var id = await SeedSourceAsync();
        var response = await CreateClient("your-api-key-here").GetAsync($"/v1/api/ip-sources/{id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("测试源", doc.RootElement.GetProperty("data").GetProperty("name").GetString());
    }

    [Fact]
    public async Task GET_ByIdMissing_Returns404()
    {
        var response = await CreateClient("your-api-key-here").GetAsync("/v1/api/ip-sources/999999");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.StartsWith("[RCODE:IP_SOURCE_NOT_FOUND]", doc.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task PUT_Update_Returns200()
    {
        var id = await SeedSourceAsync();
        var json = """{"name":"改名","provider":"url","parse_rule":"SMART_EXTRACT","url":"https://other.example/ip","address_family":"IPV6"}""";
        var response = await CreateClient("your-api-key-here").PutAsync($"/v1/api/ip-sources/{id}", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal("改名", data.GetProperty("name").GetString());
        Assert.Equal("SMART_EXTRACT", data.GetProperty("parse_rule").GetString());
        Assert.Equal("IPV6", data.GetProperty("address_family").GetString());
    }

    [Fact]
    public async Task PUT_Missing_Returns404()
    {
        var json = """{"name":"源","provider":"url","parse_rule":"PLAIN_IP","url":"https://example.invalid/ip","address_family":"IPV4"}""";
        var response = await CreateClient("your-api-key-here").PutAsync("/v1/api/ip-sources/999999", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task DELETE_Returns200_AndRemoves()
    {
        var id = await SeedSourceAsync();
        var response = await CreateClient("your-api-key-here").DeleteAsync($"/v1/api/ip-sources/{id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var after = await CreateClient("your-api-key-here").GetAsync($"/v1/api/ip-sources/{id}");
        Assert.Equal(HttpStatusCode.NotFound, after.StatusCode);
    }

    [Fact]
    public async Task DELETE_Missing_Returns404()
    {
        var response = await CreateClient("your-api-key-here").DeleteAsync("/v1/api/ip-sources/999999");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    // Rule 28: a source still referenced by a DDNS record must not be deleted.
    [Fact]
    public async Task DELETE_InUseByDdnsRecord_Returns400()
    {
        var sourceId = await SeedSourceAsync();
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var credential = new DnsAuthConfig
            {
                Name = "cred",
                ProviderType = "aliyun",
                AccessKeyId = "ak-test",
                AccessKeySecret = TestCredentialKey.Cipher.Encrypt("sk-test"),
            };
            db.DnsAuthConfigs.Add(credential);
            await db.SaveChangesAsync();
            db.DdnsRecords.Add(new DdnsRecord { Domain = "ddns.example.com", DnsAuthConfigId = credential.Id, IpSourceId = sourceId });
            await db.SaveChangesAsync();
        }
        var response = await CreateClient("your-api-key-here").DeleteAsync($"/v1/api/ip-sources/{sourceId}");
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.StartsWith("[RCODE:IP_SOURCE_IN_USE]", doc.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task POST_Test_PlainIp_Returns200WithParsedIp()
    {
        _fetcher.Body = "1.2.3.4";
        var json = """{"provider":"url","parse_rule":"PLAIN_IP","url":"https://example.invalid/ip"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ip-sources/test", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("SUCCESS", doc.RootElement.GetProperty("code").GetString());
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal("1.2.3.4", data.GetProperty("raw_response").GetString());
        Assert.Equal("1.2.3.4", data.GetProperty("ip").GetString());
        Assert.Equal("IPV4", data.GetProperty("address_family").GetString());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("error_message").ValueKind);
    }

    // A real show-IP instance may answer with a comma-separated list; the first valid IP wins.
    [Fact]
    public async Task POST_Test_CommaSeparatedList_SmartExtract_TakesFirstIp()
    {
        _fetcher.Body = "1.2.3.4, 5.6.7.8, 9.10.11.12";
        var json = """{"provider":"url","parse_rule":"SMART_EXTRACT","url":"https://example.invalid/ip"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ip-sources/test", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal("1.2.3.4", data.GetProperty("ip").GetString());
        Assert.Equal("IPV4", data.GetProperty("address_family").GetString());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("error_message").ValueKind);
    }

    // Show-IP services may emit the IPv4-mapped IPv6 form "::ffff:x.x.x.x".
    [Fact]
    public async Task POST_Test_Ipv4MappedPrefix_SmartExtract_StripsPrefix()
    {
        _fetcher.Body = " ::ffff:1.2.3.4 ";
        var json = """{"provider":"url","parse_rule":"SMART_EXTRACT","url":"https://example.invalid/ip"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ip-sources/test", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal("1.2.3.4", data.GetProperty("ip").GetString());
        Assert.Equal("IPV4", data.GetProperty("address_family").GetString());
    }

    // A parse failure still answers 200 with the reason in the body: the endpoint reports, it does not fail.
    [Fact]
    public async Task POST_Test_ParseFailure_StillReturns200WithReason()
    {
        _fetcher.Body = "hello world";
        var json = """{"provider":"url","parse_rule":"PLAIN_IP","url":"https://example.invalid/ip"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ip-sources/test", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("SUCCESS", doc.RootElement.GetProperty("code").GetString());
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal(JsonValueKind.Null, data.GetProperty("ip").ValueKind);
        Assert.Equal(JsonValueKind.String, data.GetProperty("error_message").ValueKind);
        Assert.False(string.IsNullOrEmpty(data.GetProperty("error_message").GetString()));
    }

    [Fact]
    public async Task POST_Test_MissingParseRule_Returns400()
    {
        var json = """{"provider":"url","url":"https://example.invalid/ip"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ip-sources/test", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.StartsWith("[RCODE:FIELD_REQUIRED]", doc.RootElement.GetProperty("message").GetString());
        Assert.Equal("parse_rule", doc.RootElement.GetProperty("data").GetProperty("field").GetString());
    }

    // Rule 38: a test that carries the source id refreshes that source's snapshot, and the
    // list/detail responses expose the three snapshot fields.
    [Fact]
    public async Task POST_TestWithId_RecordsSnapshot_AndResponsesExposeIt()
    {
        var id = await SeedSourceAsync();
        _fetcher.Body = "1.2.3.4";
        var json = $$"""{"id":{{id}},"provider":"url","parse_rule":"PLAIN_IP","url":"https://example.invalid/ip"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ip-sources/test", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var source = await db.PublicIpSources.AsNoTracking().SingleAsync(s => s.Id == id);
            Assert.NotNull(source.LastFetchedAt);
            Assert.Equal("1.2.3.4", source.LastIp);
            Assert.Null(source.LastErrorMessage);
        }

        var detail = await CreateClient("your-api-key-here").GetAsync($"/v1/api/ip-sources/{id}");
        var doc = JsonDocument.Parse(await detail.Content.ReadAsStringAsync());
        var data = doc.RootElement.GetProperty("data");
        Assert.True(data.TryGetProperty("last_fetched_at", out var lastFetch));
        Assert.NotEqual(JsonValueKind.Null, lastFetch.ValueKind);
        Assert.Equal("1.2.3.4", data.GetProperty("last_ip").GetString());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("last_error_message").ValueKind);
    }

    // Rule 38: a test of an unsaved configuration carries no id and refreshes no snapshot.
    [Fact]
    public async Task POST_TestWithoutId_DoesNotTouchSnapshot()
    {
        var id = await SeedSourceAsync();
        _fetcher.Body = "1.2.3.4";
        var json = """{"provider":"url","parse_rule":"PLAIN_IP","url":"https://example.invalid/ip"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ip-sources/test", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var source = await db.PublicIpSources.AsNoTracking().SingleAsync(s => s.Id == id);
        Assert.Null(source.LastFetchedAt);
        Assert.Null(source.LastIp);
        Assert.Null(source.LastErrorMessage);
    }
}
