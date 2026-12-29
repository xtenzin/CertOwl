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
/// HTTP-level tests of the DDNS record API (HI06): CRUD, validation, the manual trigger and the
/// business logs of the record lifecycle. The fetcher and the cloud operator are faked.
/// </summary>
public class DdnsRecordsControllerTests : IDisposable
{
    private readonly TestSqliteDatabase _sqlite = new();
    private readonly DdnsServiceTests.FakeIpFetcher _fetcher = new();
    private readonly DdnsServiceTests.FakeRecordOperator _recordOp = new();
    private readonly WebApplication _app;
    private readonly HttpClient _client;
    private readonly string _baseUrl;

    public DdnsRecordsControllerTests()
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
        builder.Services.AddSingleton<IDnsRecordOperator>(_recordOp);
        builder.Services.AddSingleton<IPlatformRegistry>(new PlatformRegistry(new IProviderComponent[] { _recordOp }));
        builder.Services.AddSingleton<IIpSourceSnapshotStore, DbIpSourceSnapshotStore>();
        builder.Services.AddSingleton<IpSourceService>();
        builder.Services.AddScoped<DdnsService>();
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

    // Seeds a credential and one IP source; returns (credentialId, sourceId).
    private async Task<(int CredentialId, int SourceId)> SeedRefsAsync(string family = "ipv4")
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var credential = new DnsAuthConfig
        {
            Name = "cred",
            ProviderType = "aliyun",
            AccessKeyId = "ak-test",
            AccessKeySecret = TestCredentialKey.Cipher.Encrypt("sk-test"),
        };
        var source = new PublicIpSource
        {
            Name = "src",
            Provider = "url",
            ParseRule = "plain_ip",
            Url = "https://example.invalid/ip",
            AddressFamily = family,
        };
        db.DnsAuthConfigs.Add(credential);
        db.PublicIpSources.Add(source);
        await db.SaveChangesAsync();
        return (credential.Id, source.Id);
    }

    // Seeds a full record on top of fresh refs; returns the record id.
    private async Task<int> SeedRecordAsync(string domain, string family = "ipv4")
    {
        var (credentialId, sourceId) = await SeedRefsAsync(family);
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var record = new DdnsRecord
        {
            Domain = domain,
            DnsAuthConfigId = credentialId,
            IpSourceId = sourceId,
            UpdateIntervalSeconds = 600,
            Enabled = true,
        };
        db.DdnsRecords.Add(record);
        await db.SaveChangesAsync();
        return record.Id;
    }

    [Fact]
    public async Task POST_CreateValid_Returns201()
    {
        var (credentialId, sourceId) = await SeedRefsAsync();
        var json = $$"""{"domain":"ddns.example.com","dns_auth_config_id":{{credentialId}},"ip_source_id":{{sourceId}}}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ddns-records", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("SUCCESS", doc.RootElement.GetProperty("code").GetString());
        var data = doc.RootElement.GetProperty("data");
        Assert.True(data.GetProperty("id").GetInt32() > 0);
        Assert.Equal("A", data.GetProperty("record_type").GetString());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("last_result").ValueKind);
        Assert.Equal("", data.GetProperty("current_ip").GetString());
        Assert.Equal(600, data.GetProperty("update_interval_seconds").GetInt32());
        Assert.True(data.GetProperty("enabled").GetBoolean());
    }

    // Rule 33: the description round-trips through create.
    [Fact]
    public async Task POST_CreateWithDescription_ReturnsItBack()
    {
        var (credentialId, sourceId) = await SeedRefsAsync();
        var json = $$"""{"domain":"ddns.example.com","dns_auth_config_id":{{credentialId}},"ip_source_id":{{sourceId}},"description":"edge box"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ddns-records", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("edge box", doc.RootElement.GetProperty("data").GetProperty("description").GetString());
    }

    // Rule 33: a description over the local limit is rejected with its own code.
    [Fact]
    public async Task POST_CreateDescriptionTooLong_Returns400()
    {
        var (credentialId, sourceId) = await SeedRefsAsync();
        var json = $$"""{"domain":"ddns.example.com","dns_auth_config_id":{{credentialId}},"ip_source_id":{{sourceId}},"description":"{{new string('D', 513)}}"}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ddns-records", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Contains("DDNS_DESCRIPTION_TOO_LONG", doc.RootElement.GetProperty("message").GetString());
    }

    // Rule 33: an omitted description keeps the stored one; an empty string clears it.
    [Fact]
    public async Task PUT_Description_OmittedKeepsEmptyClears()
    {
        var (credentialId, sourceId) = await SeedRefsAsync();
        var create = $$"""{"domain":"ddns.example.com","dns_auth_config_id":{{credentialId}},"ip_source_id":{{sourceId}},"description":"edge box"}""";
        var created = await CreateClient("your-api-key-here").PostAsync("/v1/api/ddns-records", new StringContent(create, Encoding.UTF8, "application/json"));
        var id = JsonDocument.Parse(await created.Content.ReadAsStringAsync()).RootElement.GetProperty("data").GetProperty("id").GetInt32();
        var keep = await CreateClient("your-api-key-here").PutAsync($"/v1/api/ddns-records/{id}", new StringContent($$"""{"domain":"ddns.example.com","dns_auth_config_id":{{credentialId}},"ip_source_id":{{sourceId}}}""", Encoding.UTF8, "application/json"));
        var keepDoc = JsonDocument.Parse(await keep.Content.ReadAsStringAsync());
        Assert.Equal("edge box", keepDoc.RootElement.GetProperty("data").GetProperty("description").GetString());
        var clear = await CreateClient("your-api-key-here").PutAsync($"/v1/api/ddns-records/{id}", new StringContent($$"""{"domain":"ddns.example.com","dns_auth_config_id":{{credentialId}},"ip_source_id":{{sourceId}},"description":""}""", Encoding.UTF8, "application/json"));
        var clearDoc = JsonDocument.Parse(await clear.Content.ReadAsStringAsync());
        Assert.Equal(JsonValueKind.Null, clearDoc.RootElement.GetProperty("data").GetProperty("description").ValueKind);
    }

    [Theory]
    [InlineData("example")]       // fewer than two levels
    [InlineData("*.example.com")] // wildcard
    [InlineData("")]              // empty
    [InlineData("   ")]           // whitespace only
    public async Task POST_CreateInvalidDomain_Returns400(string domain)
    {
        var (credentialId, sourceId) = await SeedRefsAsync();
        var json = $$"""{"domain":"{{domain}}","dns_auth_config_id":{{credentialId}},"ip_source_id":{{sourceId}}}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ddns-records", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.StartsWith("[RCODE:DDNS_DOMAIN_INVALID]", doc.RootElement.GetProperty("message").GetString());
        Assert.Equal("domain", doc.RootElement.GetProperty("data").GetProperty("field").GetString());
    }

    [Fact]
    public async Task POST_CreateDuplicateDomain_Returns400()
    {
        var (credentialId, sourceId) = await SeedRefsAsync();
        var json = $$"""{"domain":"dup.example.com","dns_auth_config_id":{{credentialId}},"ip_source_id":{{sourceId}}}""";
        var first = await CreateClient("your-api-key-here").PostAsync("/v1/api/ddns-records", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, first.StatusCode);
        var second = await CreateClient("your-api-key-here").PostAsync("/v1/api/ddns-records", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, second.StatusCode);
        var doc = JsonDocument.Parse(await second.Content.ReadAsStringAsync());
        Assert.StartsWith("[RCODE:DDNS_DOMAIN_EXISTS]", doc.RootElement.GetProperty("message").GetString());
        Assert.Equal("domain", doc.RootElement.GetProperty("data").GetProperty("field").GetString());
    }

    [Fact]
    public async Task POST_CreateIntervalBelowFloor_Returns400()
    {
        var (credentialId, sourceId) = await SeedRefsAsync();
        var json = $$"""{"domain":"fast.example.com","dns_auth_config_id":{{credentialId}},"ip_source_id":{{sourceId}},"update_interval_seconds":5}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ddns-records", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.StartsWith("[RCODE:DDNS_INTERVAL_INVALID]", doc.RootElement.GetProperty("message").GetString());
        Assert.Equal("update_interval_seconds", doc.RootElement.GetProperty("data").GetProperty("field").GetString());
    }

    [Fact]
    public async Task POST_CreateUnknownIpSource_Returns400()
    {
        var (credentialId, _) = await SeedRefsAsync();
        var json = $$"""{"domain":"ref.example.com","dns_auth_config_id":{{credentialId}},"ip_source_id":999999}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ddns-records", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.StartsWith("[RCODE:IP_SOURCE_REF_NOT_FOUND]", doc.RootElement.GetProperty("message").GetString());
        Assert.Equal("ip_source_id", doc.RootElement.GetProperty("data").GetProperty("field").GetString());
    }

    [Fact]
    public async Task POST_CreateUnknownDnsConfig_Returns400()
    {
        var (_, sourceId) = await SeedRefsAsync();
        var json = $$"""{"domain":"ref2.example.com","dns_auth_config_id":999999,"ip_source_id":{{sourceId}}}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ddns-records", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.StartsWith("[RCODE:DNS_CONFIG_NOT_FOUND]", doc.RootElement.GetProperty("message").GetString());
        Assert.Equal("dns_auth_config_id", doc.RootElement.GetProperty("data").GetProperty("field").GetString());
    }

    [Fact]
    public async Task GET_List_ReturnsItemsWithRecordTypes()
    {
        await SeedRecordAsync("one.example.com");
        await SeedRecordAsync("two.example.com", family: "ipv6");
        var response = await CreateClient("your-api-key-here").GetAsync("/v1/api/ddns-records");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal(2, data.GetProperty("total").GetInt32());
        var items = data.GetProperty("items").EnumerateArray().ToList();
        Assert.Equal(2, items.Count);
        var one = items.First(i => i.GetProperty("domain").GetString() == "one.example.com");
        var two = items.First(i => i.GetProperty("domain").GetString() == "two.example.com");
        Assert.Equal("A", one.GetProperty("record_type").GetString());
        Assert.Equal("AAAA", two.GetProperty("record_type").GetString());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("page").ValueKind);
    }

    [Fact]
    public async Task GET_ByIdMissing_Returns404()
    {
        var response = await CreateClient("your-api-key-here").GetAsync("/v1/api/ddns-records/999999");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.StartsWith("[RCODE:DDNS_RECORD_NOT_FOUND]", doc.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task PUT_Update_Returns200()
    {
        var id = await SeedRecordAsync("upd.example.com");
        var (credentialId, sourceId) = await SeedRefsAsync();
        var json = $$"""{"domain":"upd.example.com","dns_auth_config_id":{{credentialId}},"ip_source_id":{{sourceId}},"update_interval_seconds":60,"enabled":false}""";
        var response = await CreateClient("your-api-key-here").PutAsync($"/v1/api/ddns-records/{id}", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal(60, data.GetProperty("update_interval_seconds").GetInt32());
        Assert.False(data.GetProperty("enabled").GetBoolean());
        Assert.Equal("A", data.GetProperty("record_type").GetString());
    }

    [Fact]
    public async Task PUT_Missing_Returns404()
    {
        var (credentialId, sourceId) = await SeedRefsAsync();
        var json = $$"""{"domain":"ghost.example.com","dns_auth_config_id":{{credentialId}},"ip_source_id":{{sourceId}}}""";
        var response = await CreateClient("your-api-key-here").PutAsync("/v1/api/ddns-records/999999", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task DELETE_Returns200_AndWritesBusinessLog()
    {
        var id = await SeedRecordAsync("del.example.com");
        var response = await CreateClient("your-api-key-here").DeleteAsync($"/v1/api/ddns-records/{id}");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var log = await db.ActivityLogs.SingleAsync(l => l.TargetType == "ddns_record" && l.TargetId == id && l.ActionType == "Delete");
            Assert.Equal("Success", log.Result);
            Assert.Contains("del.example.com", log.Detail);
            Assert.Null(await db.DdnsRecords.FindAsync(id));
        }
    }

    // The create log must carry the real record id: the insert happens first, then the log.
    [Fact]
    public async Task POST_Create_WritesBusinessLogWithRecordId()
    {
        var (credentialId, sourceId) = await SeedRefsAsync();
        var json = $$"""{"domain":"log.example.com","dns_auth_config_id":{{credentialId}},"ip_source_id":{{sourceId}}}""";
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ddns-records", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var id = doc.RootElement.GetProperty("data").GetProperty("id").GetInt32();
        Assert.True(id > 0);
        Assert.True(doc.RootElement.GetProperty("data").TryGetProperty("last_run_at", out _)); // rule 36 field is on the wire
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var log = await db.ActivityLogs.SingleAsync(l => l.TargetType == "ddns_record" && l.TargetId == id && l.ActionType == "Create");
            Assert.Equal("Success", log.Result);
            Assert.Contains("log.example.com", log.Detail);
        }
    }

    [Fact]
    public async Task POST_TriggerWithoutBody_CreatesAndReturnsSuccess()
    {
        var id = await SeedRecordAsync("go.example.com");
        _fetcher.Body = "1.2.3.4";
        var response = await CreateClient("your-api-key-here").PostAsync($"/v1/api/ddns-records/{id}/trigger", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.Equal("SUCCESS", doc.RootElement.GetProperty("code").GetString());
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal("go.example.com", data.GetProperty("domain").GetString());
        Assert.Equal("manual", data.GetProperty("action_type").GetString());
        Assert.Equal("SUCCESS", data.GetProperty("result").GetString());
        Assert.Equal(JsonValueKind.Null, data.GetProperty("error_message").ValueKind);
        Assert.Contains("create A [1.2.3.4]", _recordOp.Calls);
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var record = await db.DdnsRecords.FindAsync(id);
            Assert.NotNull(record);
            Assert.Equal("1.2.3.4", record.CurrentIp);
            Assert.Equal("SUCCESS", record.LastResult);
            Assert.NotNull(record.LastUpdatedAt);
        }
    }

    // Rule 32: never overwrite automatically; a conflicting type fails the run and leaves the cloud untouched.
    [Fact]
    public async Task POST_TriggerConflictWithoutOverwrite_FailsAndLeavesCloudUntouched()
    {
        var id = await SeedRecordAsync("conflict.example.com");
        _fetcher.Body = "1.2.3.4";
        _recordOp.Rows.Add(new DnsRecordRow("conflict.example.com", "CNAME", new[] { "alias.example.net" }, "row-1"));
        var response = await CreateClient("your-api-key-here").PostAsync($"/v1/api/ddns-records/{id}/trigger", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal("FAILED", data.GetProperty("result").GetString());
        Assert.Contains("other type(s)", data.GetProperty("error_message").GetString());
        Assert.Equal(new[] { "list" }, _recordOp.Calls);
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var record = await db.DdnsRecords.FindAsync(id);
            Assert.NotNull(record);
            Assert.Equal("FAILED", record.LastResult);
            Assert.Equal("", record.CurrentIp);
            Assert.Contains("other type(s)", record.LastErrorMessage);
        }
    }

    [Fact]
    public async Task POST_TriggerConflictWithOverwrite_Succeeds()
    {
        var id = await SeedRecordAsync("ow.example.com");
        _fetcher.Body = "1.2.3.4";
        _recordOp.Rows.Add(new DnsRecordRow("ow.example.com", "CNAME", new[] { "alias.example.net" }, "row-1"));
        var json = """{"overwrite":true}""";
        var response = await CreateClient("your-api-key-here").PostAsync($"/v1/api/ddns-records/{id}/trigger", new StringContent(json, Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal("SUCCESS", data.GetProperty("result").GetString());
        Assert.Contains("delete row-1", _recordOp.Calls);
        Assert.Contains("create A [1.2.3.4]", _recordOp.Calls);
        var row = Assert.Single(_recordOp.Rows);
        Assert.Equal("A", row.Type);
        using (var scope = _app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var record = await db.DdnsRecords.FindAsync(id);
            Assert.NotNull(record);
            Assert.Equal("1.2.3.4", record.CurrentIp);
            Assert.Equal("SUCCESS", record.LastResult);
        }
    }

    [Fact]
    public async Task POST_TriggerMissingRecord_Returns404()
    {
        var response = await CreateClient("your-api-key-here").PostAsync("/v1/api/ddns-records/999999/trigger", null);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        Assert.StartsWith("[RCODE:DDNS_RECORD_NOT_FOUND]", doc.RootElement.GetProperty("message").GetString());
    }
}
