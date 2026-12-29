using System;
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
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CertOwl.Tests;

/// <summary>
/// Issue endpoint (POST /v1/api/domains/{id}/issue) phase 1 tests.
/// Phase 1: the skeleton method body throws NotImplementedException, and the tests assert the expected behavior (they should FAIL).
/// </summary>
public class DomainsIssueEndpointTests : System.IDisposable
{
    private readonly TestSqliteDatabase _sqlite = new();
    private readonly WebApplication _app;
    private readonly string _baseUrl;
    private readonly AppDbContext _db;

    public DomainsIssueEndpointTests()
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
        builder.Services.AddScoped<CertOwl.Core.Abstractions.IIssuer, CertOwl.Services.CertesIssuer>();
        builder.Services.AddScoped<CertOwl.Services.IssuanceService>();
        builder.Services.AddScoped<CertOwl.Services.CertificateService>();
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

        app.UseMiddleware<ApiKeyAuthenticationMiddleware>();
        app.MapRazorPages();
        app.MapControllers();

        _app = app;
        _baseUrl = $"http://localhost:{port}/";
        app.Urls.Add(_baseUrl);
        _db = app.Services.GetRequiredService<AppDbContext>();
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

    private HttpClient CreateClient(string apiKey = "your-api-key-here")
    {
        var client = new HttpClient { BaseAddress = new Uri(_baseUrl) };
        client.DefaultRequestHeaders.Add("X-API-Key", apiKey);
        return client;
    }

    public void Dispose()
    {
        _sqlite.Dispose();
        try { _app?.StopAsync(CancellationToken.None).GetAwaiter().GetResult(); } catch { }
    }

    /// <summary>T1: POST /v1/api/domains/999999/issue (nonexistent id) with a valid X-API-Key → 404, response body code=404.</summary>
    [Fact]
    public async Task T1_Issue_NonExistentDomain_Returns404()
    {
        var response = await CreateClient().PostAsync("/v1/api/domains/999999/issue", null);
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var json = System.Text.Json.JsonSerializer.Deserialize<JsonElement>(body);
        Assert.Equal(404, json.GetProperty("code").GetInt32());
    }

    /// <summary>T2: create a Domain (Status="Pending", Type="Single", linked to a DnsAuthConfig), then POST /issue → 200, body.code="FAILURE", body.data.domainId=id.</summary>
    [Fact]
    public async Task T2_Issue_ExistingDomain_ReturnsFailure()
    {
        var dnsConfig = new DnsAuthConfig
        {
            ProviderType = "aliyun",
            AccessKeyId = "test-key",
            AccessKeySecret = TestCredentialKey.Cipher.Encrypt("test-secret"),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _db.DnsAuthConfigs.Add(dnsConfig);
        await _db.SaveChangesAsync();

        var domain = new Domain
        {
            Name = "test.example.com",
            Type = "Single",
            DnsAuthConfigId = dnsConfig.Id,
            Status = "Pending",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _db.Domains.Add(domain);
        await _db.SaveChangesAsync();

        var response = await CreateClient().PostAsync($"/v1/api/domains/{domain.Id}/issue", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var json = System.Text.Json.JsonSerializer.Deserialize<JsonElement>(body);
        Assert.Equal("FAILURE", json.GetProperty("code").GetString());
        Assert.Equal(domain.Id, json.GetProperty("data").GetProperty("domain_id").GetInt32());
    }

    /// <summary>T3: re-read the Domain after T2 → Status is "Pending" (a failed issuance falls back to Pending, not RenewFailed).</summary>
    [Fact]
    public async Task T3_Issue_FailureRetriesToPending()
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();

        var dnsConfig = new DnsAuthConfig
        {
            ProviderType = "aliyun",
            AccessKeyId = "test-key",
            AccessKeySecret = TestCredentialKey.Cipher.Encrypt("test-secret"),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.DnsAuthConfigs.Add(dnsConfig);
        await db.SaveChangesAsync();

        var domain = new Domain
        {
            Name = "test2.example.com",
            Type = "Single",
            DnsAuthConfigId = dnsConfig.Id,
            Status = "Pending",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        db.Domains.Add(domain);
        await db.SaveChangesAsync();

        var response = await CreateClient().PostAsync($"/v1/api/domains/{domain.Id}/issue", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);

        var refreshed = await _db.Domains.FindAsync(domain.Id);
        Assert.Equal("Pending", refreshed.Status);
    }

    /// <summary>T4: create a Domain whose DnsAuthConfigId dangles (points to a nonexistent config), POST /issue → 200, code="FAILURE", message contains "DNS auth config not found".</summary>
    [Fact]
    public async Task T4_Issue_BadDnsAuthConfigId_ReturnsFailure()
    {
        var domain = new Domain
        {
            Name = "test3.example.com",
            Type = "Single",
            DnsAuthConfigId = 999999,
            Status = "Pending",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _db.Domains.Add(domain);
        await _db.SaveChangesAsync();

        var response = await CreateClient().PostAsync($"/v1/api/domains/{domain.Id}/issue", null);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var body = await response.Content.ReadAsStringAsync();
        var json = System.Text.Json.JsonSerializer.Deserialize<JsonElement>(body);
        Assert.Equal("FAILURE", json.GetProperty("code").GetString());
        var message = json.GetProperty("message").GetString();
        Assert.Contains("DNS auth config not found", message);
        Assert.StartsWith("[RCODE:CONFIG_NOT_FOUND]", message);
    }
}
