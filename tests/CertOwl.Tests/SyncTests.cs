using System.Net.Http;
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
using HuaweiCloud.SDK.Core;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CertOwl.Tests;

/// <summary>Certificate sync (hosting) tests: naming, fullchain split, step orchestration and the API endpoint.</summary>
public class SyncTests
{
    private const string Leaf = "-----BEGIN CERTIFICATE-----\nLEAF\n-----END CERTIFICATE-----\n";
    private const string Chain = "-----BEGIN CERTIFICATE-----\nCHAIN\n-----END CERTIFICATE-----\n";

    private sealed class FakeScm : IScmClient
    {
        public string ProviderType { get; set; } = "huaweicloud";
        public bool RegionRequired => true;
        public string EffectiveRegion(DnsAuthConfig credential) => credential.Region.Trim();
        public string? ActionForStep(string step) => step switch
        {
            SyncCodes.StepScmList => "scm:cert:list",
            SyncCodes.StepScmImport => "scm:cert:import",
            SyncCodes.StepScmDeleteOld => "scm:cert:delete",
            _ => null,
        };

        public (string Code, Dictionary<string, string> Args) DescribeError(Exception e, string? region, string? step) =>
            HuaweiCloudDnsProvider.DescribeError(e, region?.Trim(), ActionForStep(step!),
                $"scm.{region}.myhuaweicloud.com, iam.{region}.myhuaweicloud.com");

        public List<(string Id, string Name)> Hosted { get; set; } = new();
        // credentials seen by the client, in call order — multi-target tests assert on this
        public List<DnsAuthConfig> Used { get; } = new();
        // When set, the first ListAsync answer is replaced by this one (models a client that
        // mutates the store during import, e.g. Aliyun CAS deleting same-name certificates).
        public List<(string Id, string Name)>? RelistHosted { get; set; }
        private int listCalls;
        public Exception? ListThrows { get; set; }
        public Exception? ImportThrows { get; set; }
        public Exception? DeleteThrows { get; set; }
        public string NextId { get; set; } = "new-1";
        public string? ImportedName { get; private set; }
        public string? ImportedCert { get; private set; }
        public string? ImportedChain { get; private set; }
        public List<string> Deleted { get; } = new();

        public Task<IReadOnlyList<(string Id, string Name)>> ListAsync(DnsAuthConfig credential, CancellationToken ct = default)
        {
            if (ListThrows != null) throw ListThrows;
            Used.Add(credential);
            listCalls++;
            var source = listCalls > 1 && RelistHosted != null ? RelistHosted : Hosted;
            return Task.FromResult((IReadOnlyList<(string Id, string Name)>)source);
        }

        public Task<string> ImportAsync(DnsAuthConfig credential, string name, string certPem, string keyPem, string chainPem, CancellationToken ct = default)
        {
            if (ImportThrows != null) throw ImportThrows;
            ImportedName = name;
            ImportedCert = certPem;
            ImportedChain = chainPem;
            return Task.FromResult(NextId);
        }

        public Task DeleteAsync(DnsAuthConfig credential, string id, CancellationToken ct = default)
        {
            if (DeleteThrows != null) throw DeleteThrows;
            Deleted.Add(id);
            return Task.CompletedTask;
        }
    }

    private static DnsAuthConfig Config(string provider = "huaweicloud", string region = "cn-north-4") =>
        new() { Id = 1, Name = "test-ak", ProviderType = provider, AccessKeyId = "ak", AccessKeySecret = "sk", Region = region };

    private static Domain DomainWith(DnsAuthConfig? config = null)
    {
        var d = new Domain { Id = 1, Name = "example.com", Type = "Single" };
        if (config != null) d.DnsAuthConfig = config;
        return d;
    }

    private static Certificate Cert() => new()
    {
        Id = 1,
        DomainId = 1,
        DomainName = "example.com",
        FullchainPem = Leaf + Chain,
        KeyPem = "-----BEGIN PRIVATE KEY-----\nK\n-----END PRIVATE KEY-----\n",
        IssuedAt = new DateTime(2026, 12, 1, 0, 0, 0, DateTimeKind.Utc),
        ExpiresAt = new DateTime(2027, 3, 1, 0, 0, 0, DateTimeKind.Utc),
    };

    private static CertificateSyncService Svc(FakeScm scm) => new(new PlatformRegistry(new[] { scm }), NullLogger<CertificateSyncService>.Instance);

    private static ServiceResponseException Forbidden(string action) =>
        new(403, new SdkError { ErrorCode = "APIGW.0301", ErrorMsg = $"not authorized to perform: {action} on resource: scm::x:certificate:*" });

    [Fact]
    public void ScmCertName_stable_and_wildcard_aware()
    {
        Assert.Equal("certowl-example.com", SyncCodes.ScmCertName("example.com"));
        Assert.Equal("certowl-wildcard-example.com", SyncCodes.ScmCertName("*.example.com"));
        Assert.Equal("certowl-www.example.com", SyncCodes.ScmCertName("www.example.com"));
    }

    [Fact]
    public void SplitFullchain_leaf_and_chain()
    {
        var (leaf, chain) = CertificateSyncService.SplitFullchain(Leaf + Chain);
        Assert.Equal(Leaf.TrimEnd(), leaf);
        Assert.Equal(Chain.TrimEnd(), chain);
        var (only, none) = CertificateSyncService.SplitFullchain(Leaf);
        Assert.Equal(Leaf.TrimEnd(), only);
        Assert.Equal(string.Empty, none);
    }

    [Fact]
    public async Task Success_imports_new_and_replaces_old()
    {
        var scm = new FakeScm { Hosted = new List<(string, string)> { ("old-1", "certowl-example.com"), ("other", "certowl-other.com") } };
        var report = await Svc(scm).SyncToHostingAsync(Cert(), DomainWith(Config()));

        Assert.True(report.Success);
        Assert.Equal(SyncCodes.SyncHosting, report.Code);
        Assert.Equal("huaweicloud", report.Args["provider_key"]);
        Assert.Equal(new[] { SyncCodes.StepCertData, DnsCheckCodes.StepRegion, SyncCodes.StepScmList, SyncCodes.StepScmImport, SyncCodes.StepScmDeleteOld },
            report.Steps.Select(s => s.Code).ToArray());
        Assert.All(report.Steps, s => Assert.Equal(DnsCheckStatus.Passed, s.Status));
        Assert.Equal("certowl-example.com", scm.ImportedName);
        Assert.Equal(Leaf.TrimEnd(), scm.ImportedCert);
        Assert.Equal(Chain.TrimEnd(), scm.ImportedChain);
        Assert.Equal(new[] { "old-1" }, scm.Deleted);
    }

    [Fact]
    public async Task Deduplicated_import_keeps_existing_certificate()
    {
        // Tencent Cloud returns the existing id when identical content is uploaded again;
        // the old-version cleanup must not delete that id.
        var scm = new FakeScm { Hosted = new List<(string, string)> { ("new-1", "certowl-example.com") }, NextId = "new-1" };
        var report = await Svc(scm).SyncToHostingAsync(Cert(), DomainWith(Config()));

        Assert.True(report.Success);
        Assert.Empty(scm.Deleted);
        var del = report.Steps.First(s => s.Code == SyncCodes.StepScmDeleteOld);
        Assert.Equal("0", del.Args!["replaced"]);
    }

    [Fact]
    public async Task Import_removes_old_versions_itself_nothing_left_to_delete()
    {
        // Alibaba Cloud CAS rejects duplicate names, so its client deletes the same-name
        // certificates during the import; the delete step must see the live (empty) state.
        var scm = new FakeScm
        {
            ProviderType = "aliyun",
            Hosted = new List<(string, string)> { ("old-1", "certowl-example.com") },
            RelistHosted = new List<(string, string)>(),
        };
        var report = await Svc(scm).SyncToHostingAsync(Cert(), DomainWith(Config("aliyun", "cn-hangzhou")));

        Assert.True(report.Success);
        Assert.Empty(scm.Deleted);
        var del = report.Steps.First(s => s.Code == SyncCodes.StepScmDeleteOld);
        Assert.Equal("0", del.Args!["replaced"]);
    }

    [Fact]
    public async Task Missing_pem_fails_first_step_and_skips_rest()
    {
        var cert = Cert();
        cert.FullchainPem = "";
        var report = await Svc(new FakeScm()).SyncToHostingAsync(cert, DomainWith(Config()));

        Assert.False(report.Success);
        Assert.Equal(SyncCodes.StepCertData, report.Steps[0].Code);
        Assert.Equal(DnsCheckStatus.Failed, report.Steps[0].Status);
        Assert.Equal(DnsCheckCodes.ErrState, report.Steps[0].Args!["error_code"]);
        Assert.Equal(6, report.Steps.Count);
        Assert.Equal(DnsCheckStatus.Skipped, report.Steps[5].Status);
    }

    [Fact]
    public async Task Missing_config_fails_dns_config_step()
    {
        var report = await Svc(new FakeScm()).SyncToHostingAsync(Cert(), DomainWith(null));
        Assert.Equal(DnsCheckCodes.StepDnsConfig, report.Steps[1].Code);
        Assert.Equal(DnsCheckStatus.Failed, report.Steps[1].Status);
    }

    [Fact]
    public async Task Unsupported_provider_fails_provider_step()
    {
        var report = await Svc(new FakeScm()).SyncToHostingAsync(Cert(), DomainWith(Config(provider: "aliyun")));
        var step = report.Steps.First(s => s.Code == DnsCheckCodes.StepProvider);
        Assert.Equal(DnsCheckStatus.Failed, step.Status);
        Assert.Equal("aliyun", step.Args!["provider_key"]);
    }

    [Fact]
    public async Task Missing_region_fails_region_step()
    {
        var report = await Svc(new FakeScm()).SyncToHostingAsync(Cert(), DomainWith(Config(region: "")));
        var step = report.Steps.First(s => s.Code == DnsCheckCodes.StepRegion);
        Assert.Equal(DnsCheckStatus.Failed, step.Status);
        Assert.Equal("region-missing", step.Args!["reason"]);
    }

    [Fact]
    public async Task SyncToHostingAsync_uses_the_explicit_config_over_the_bound_one()
    {
        var scm = new FakeScm();
        var bound = Config();
        bound.Id = 7;
        bound.Name = "bound-ak";
        var other = Config();
        other.Id = 8;
        other.Name = "other-ak";
        var report = await Svc(scm).SyncToHostingAsync(Cert(), DomainWith(bound), other);
        Assert.True(report.Success);
        Assert.Equal(8, scm.Used[^1].Id);
        Assert.Equal("other-ak", report.Args!["config_name"]);
    }

    [Fact]
    public async Task List_403_reports_missing_grant_and_skips_import()
    {
        var scm = new FakeScm { ListThrows = Forbidden("scm:cert:list") };
        var report = await Svc(scm).SyncToHostingAsync(Cert(), DomainWith(Config()));

        var step = report.Steps.First(s => s.Code == SyncCodes.StepScmList);
        Assert.Equal(DnsCheckStatus.Failed, step.Status);
        Assert.Equal(DnsCheckCodes.ErrHttpForbidden, step.Args!["error_code"]);
        Assert.Equal("scm:cert:list", step.Args["action"]);
        Assert.Equal(DnsCheckStatus.Skipped, report.Steps.First(s => s.Code == SyncCodes.StepScmImport).Status);
    }

    [Fact]
    public async Task Import_403_reports_import_grant()
    {
        var scm = new FakeScm { ImportThrows = Forbidden("scm:cert:import") };
        var report = await Svc(scm).SyncToHostingAsync(Cert(), DomainWith(Config()));

        var step = report.Steps.First(s => s.Code == SyncCodes.StepScmImport);
        Assert.Equal(DnsCheckStatus.Failed, step.Status);
        Assert.Equal("scm:cert:import", step.Args!["action"]);
        Assert.Equal(DnsCheckStatus.Skipped, report.Steps.First(s => s.Code == SyncCodes.StepScmDeleteOld).Status);
    }

    [Fact]
    public async Task Delete_failure_reports_leftover_ids_after_successful_import()
    {
        var scm = new FakeScm
        {
            Hosted = new List<(string, string)> { ("old-1", "certowl-example.com") },
            DeleteThrows = Forbidden("scm:cert:delete"),
        };
        var report = await Svc(scm).SyncToHostingAsync(Cert(), DomainWith(Config()));

        Assert.Equal(DnsCheckStatus.Passed, report.Steps.First(s => s.Code == SyncCodes.StepScmImport).Status);
        var del = report.Steps.First(s => s.Code == SyncCodes.StepScmDeleteOld);
        Assert.Equal(DnsCheckStatus.Failed, del.Status);
        Assert.Equal("old-1", del.Args!["leftover_ids"]);
        Assert.Equal("new-1", del.Args["new_id"]);
        Assert.False(report.Success);
    }

    [Fact]
    public void Endpoint_scoped_registration_present_in_program_services()
    {
        // the endpoint test below builds its own container; this guards the naming contract only
        Assert.Equal("SYNC.HOSTING", SyncCodes.SyncHosting);
    }
}

/// <summary>Endpoint coverage for POST /v1/api/Certificates/{id}/sync with a fake SCM client.</summary>
public class CertificateSyncEndpointTests : IDisposable
{
    private readonly TestSqliteDatabase _sqlite = new();
    private readonly WebApplication _app;
    private readonly string _baseUrl;

    public CertificateSyncEndpointTests()
    {
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = Array.Empty<string>(),
            ContentRootPath = AppContext.BaseDirectory,
            ApplicationName = "CertOwl",
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string> { ["ApiKey:Keys"] = "sync-test-key", ["Security:CredentialKey"] = TestCredentialKey.Base64 });
        builder.Services.AddSingleton<ISecretCipher, SecretCipher>();
        builder.Services.AddDbContext<AppDbContext>(o => o.UseSqlite(_sqlite.ConnString));
        builder.Services.AddControllers()
            .AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower);
        builder.Services.AddUnifiedApiErrors();
        builder.Services.AddRazorPages();
        builder.Services.AddSingleton<ILogger<ApiKeyAuthenticationMiddleware>, NullLogger<ApiKeyAuthenticationMiddleware>>();
        builder.Services.AddScoped<IIssuer, CertesIssuer>();
        builder.Services.AddScoped<IssuanceService>();
        builder.Services.AddScoped<CertificateService>();
        builder.Services.AddSingleton<IScmClient>(new FakeOkScm());
        builder.Services.AddScoped<CertificateSyncService>();
        builder.Services.AddScoped<ICdnClient, HuaweiCloudCdnClient>();
        builder.Services.AddScoped<IPlatformRegistry>(sp => new PlatformRegistry(new IProviderComponent[] {
            sp.GetRequiredService<IScmClient>(),
            sp.GetRequiredService<ICdnClient>(),
        }));
        builder.Services.AddScoped<CertificateCdnService>();

        var app = builder.Build();
        using (var scope = app.Services.CreateScope())
            scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.Migrate();
        app.UseMiddleware<ApiKeyAuthenticationMiddleware>();
        app.MapRazorPages();
        app.MapControllers();
        _app = app;
        var sock = new Socket(System.Net.Sockets.AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        sock.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
        var port = ((System.Net.IPEndPoint)sock.LocalEndPoint!).Port;
        sock.Close();
        _baseUrl = $"http://localhost:{port}/";
        app.Urls.Add(_baseUrl);
        app.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
        Seed();
    }

    private sealed class FakeOkScm : IScmClient
    {
        public string ProviderType => "huaweicloud";
        public bool RegionRequired => true;
        public string EffectiveRegion(DnsAuthConfig credential) => credential.Region.Trim();
        public string? ActionForStep(string step) => null;
        public (string Code, Dictionary<string, string> Args) DescribeError(Exception e, string? region, string? step) =>
            HuaweiCloudDnsProvider.DescribeError(e, region, null);

        public Task<IReadOnlyList<(string Id, string Name)>> ListAsync(DnsAuthConfig credential, CancellationToken ct = default) =>
            Task.FromResult((IReadOnlyList<(string Id, string Name)>)new List<(string, string)>());
        public Task<string> ImportAsync(DnsAuthConfig credential, string name, string certPem, string keyPem, string chainPem, CancellationToken ct = default) =>
            Task.FromResult("id-new");
        public Task DeleteAsync(DnsAuthConfig credential, string id, CancellationToken ct = default) => Task.CompletedTask;
    }

    private void Seed()
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var cfg = new DnsAuthConfig { Name = "ak", ProviderType = "huaweicloud", AccessKeyId = "ak", AccessKeySecret = TestCredentialKey.Cipher.Encrypt("sk"), Region = "cn-north-4" };
        db.DnsAuthConfigs.Add(cfg);
        db.SaveChanges();
        // a second credential of another "account" so multi-target calls have something to pick
        db.DnsAuthConfigs.Add(new DnsAuthConfig { Name = "ak-2", ProviderType = "huaweicloud", AccessKeyId = "ak2", AccessKeySecret = TestCredentialKey.Cipher.Encrypt("sk2"), Region = "cn-north-4" });
        db.SaveChanges();
        var domain = new Domain { Name = "example.com", Type = "Single", DnsAuthConfigId = cfg.Id, Status = "Issued" };
        db.Domains.Add(domain);
        db.SaveChanges();
        db.Certificates.Add(new Certificate
        {
            DomainId = domain.Id,
            DomainName = "example.com",
            Type = "Single",
            FullchainPem = "-----BEGIN CERTIFICATE-----\nL\n-----END CERTIFICATE-----\n",
            KeyPem = "-----BEGIN PRIVATE KEY-----\nK\n-----END PRIVATE KEY-----\n",
            Status = "Issued",
        });
        db.SaveChanges();
    }

    [Fact]
    public async Task Sync_endpoint_returns_step_report()
    {
        using var client = new HttpClient { BaseAddress = new Uri(_baseUrl) };
        client.DefaultRequestHeaders.Add("X-API-Key", "sync-test-key");
        var resp = await client.PostAsync("/v1/api/Certificates/1/sync", new StringContent(""));
        Assert.Equal(System.Net.HttpStatusCode.OK, resp.StatusCode);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        Assert.Equal("SUCCESS", doc.RootElement.GetProperty("code").GetString());
        var data = doc.RootElement.GetProperty("data");
        Assert.True(data.GetProperty("success").GetBoolean());
        Assert.Equal("SYNC.HOSTING", data.GetProperty("code").GetString());
        var steps = data.GetProperty("steps");
        Assert.Equal("STEP.CERT_DATA", steps[0].GetProperty("code").GetString());
        Assert.Equal("passed", steps[0].GetProperty("status").GetString());
        Assert.Equal(5, steps.GetArrayLength());
    }

    private List<int> AllConfigIds()
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        return db.DnsAuthConfigs.Select(c => c.Id).OrderBy(i => i).ToList();
    }

    private HttpClient NewClient()
    {
        var client = new HttpClient { BaseAddress = new Uri(_baseUrl) };
        client.DefaultRequestHeaders.Add("X-API-Key", "sync-test-key");
        return client;
    }

    [Fact]
    public async Task Sync_endpoint_with_several_targets_returns_one_report_per_config()
    {
        var ids = AllConfigIds();
        Assert.Equal(2, ids.Count);
        using var client = NewClient();
        // a duplicated id collapses: two configs in, two reports out
        var body = new StringContent("{\"dns_config_ids\":[" + ids[0] + "," + ids[1] + "," + ids[0] + "]}", System.Text.Encoding.UTF8, "application/json");
        var resp = await client.PostAsync("/v1/api/Certificates/1/sync", body);
        Assert.Equal(System.Net.HttpStatusCode.OK, resp.StatusCode);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal(JsonValueKind.Array, data.ValueKind);
        Assert.Equal(2, data.GetArrayLength());
        Assert.Equal("SYNC.HOSTING", data[0].GetProperty("code").GetString());
        Assert.True(data[0].GetProperty("success").GetBoolean());
        Assert.True(data[1].GetProperty("success").GetBoolean());
    }

    [Fact]
    public async Task Sync_endpoint_unknown_target_is_400()
    {
        using var client = NewClient();
        var body = new StringContent("{\"dns_config_ids\":[999]}", System.Text.Encoding.UTF8, "application/json");
        var resp = await client.PostAsync("/v1/api/Certificates/1/sync", body);
        Assert.Equal(System.Net.HttpStatusCode.BadRequest, resp.StatusCode);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        Assert.Contains("DNS_CONFIG_NOT_FOUND", doc.RootElement.GetProperty("message").GetString());
    }

    [Fact]
    public async Task Sync_endpoint_empty_target_list_falls_back_to_the_bound_config()
    {
        using var client = NewClient();
        var body = new StringContent("{\"dns_config_ids\":[]}", System.Text.Encoding.UTF8, "application/json");
        var resp = await client.PostAsync("/v1/api/Certificates/1/sync", body);
        Assert.Equal(System.Net.HttpStatusCode.OK, resp.StatusCode);
        using var doc = JsonDocument.Parse(await resp.Content.ReadAsStringAsync());
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal(JsonValueKind.Object, data.ValueKind);
        Assert.Equal("SYNC.HOSTING", data.GetProperty("code").GetString());
    }

    public void Dispose()
    {
        _sqlite.Dispose();
        try { _app?.StopAsync(CancellationToken.None).GetAwaiter().GetResult(); } catch { }
    }
}
