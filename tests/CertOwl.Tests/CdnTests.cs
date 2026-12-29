using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CertOwl.CloudPlatforms.HuaweiCloud;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using CertOwl.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CertOwl.Tests;

/// <summary>CDN update tests: wildcard-accurate host matching and the step flow.</summary>
public class CdnTests
{
    private sealed class OkScm : IScmClient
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
            Task.FromResult("id-1");
        public Task DeleteAsync(DnsAuthConfig credential, string id, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeCdn : ICdnClient
    {
        public string ProviderType { get; set; } = "huaweicloud";
        public bool RequiresHostingCertificate { get; set; } = true;
        public string? ActionForStep(string step) => step switch
        {
            SyncCodes.StepCdnMatch => "cdn:configuration:queryDomainList",
            SyncCodes.StepCdnHttps => "cdn:configuration:batchModifyHttpsConf",
            _ => null,
        };

        public (string Code, Dictionary<string, string> Args) DescribeError(Exception e, string? step) =>
            HuaweiCloudDnsProvider.DescribeError(e, HuaweiCloudCdnClient.CdnServiceRegion, ActionForStep(step), "cdn.myhuaweicloud.com");

        public List<(string Domain, string Status, int HttpsSwitch)> Domains { get; set; } = new();
        // credential seen by QueryDomainsAsync — multi-target tests assert on this
        public DnsAuthConfig? UsedConfig { get; private set; }
        public Exception? MatchThrows { get; set; }
        public Exception? UpdateThrows { get; set; }
        public List<(string Domain, string Status, string Reason)> UpdateResult { get; set; } = new();
        public List<string>? UpdatedHosts { get; private set; }
        public string? UpdatedCertName { get; private set; }
        public string? UpdatedScmCertId { get; private set; }

        public Task<IReadOnlyList<(string Domain, string Status, int HttpsSwitch)>> QueryDomainsAsync(DnsAuthConfig credential, CancellationToken ct = default)
        {
            if (MatchThrows != null) throw MatchThrows;
            UsedConfig = credential;
            return Task.FromResult((IReadOnlyList<(string Domain, string Status, int HttpsSwitch)>)Domains);
        }

        public CdnBinding? UpdatedBinding { get; private set; }

        public Task<IReadOnlyList<(string Domain, string Status, string Reason)>> UpdateHttpsCertificateAsync(DnsAuthConfig credential, IReadOnlyList<string> hosts, CdnBinding binding, CancellationToken ct = default)
        {
            if (UpdateThrows != null) throw UpdateThrows;
            UpdatedHosts = hosts.ToList();
            UpdatedCertName = binding.CertName;
            UpdatedScmCertId = binding.HostingCertId;
            UpdatedBinding = binding;
            return Task.FromResult((IReadOnlyList<(string Domain, string Status, string Reason)>)UpdateResult);
        }
    }

    private static DnsAuthConfig Config() =>
        new() { Id = 1, Name = "ak", ProviderType = "huaweicloud", AccessKeyId = "ak", AccessKeySecret = "sk", Region = "cn-north-4" };

    private static Certificate Cert() => new()
    {
        Id = 1,
        DomainId = 1,
        DomainName = "example.com",
        FullchainPem = "-----BEGIN CERTIFICATE-----\nL\n-----END CERTIFICATE-----\n",
        KeyPem = "-----BEGIN PRIVATE KEY-----\nK\n-----END PRIVATE KEY-----\n",
        ExpiresAt = new DateTime(2027, 1, 1, 0, 0, 0, DateTimeKind.Utc),
    };

    private static Domain Domain(string name) =>
        new() { Id = 1, Name = name, Type = name.StartsWith("*.") ? "Wildcard" : "Single", DnsAuthConfig = Config() };

    private static CertificateCdnService Svc(FakeCdn cdn) =>
        new(new CertificateSyncService(new PlatformRegistry(new[] { new OkScm() }), NullLogger<CertificateSyncService>.Instance), new PlatformRegistry(new[] { cdn }), NullLogger<CertificateCdnService>.Instance);

    [Theory]
    [InlineData("example.com", "example.com", true)]
    [InlineData("example.com", "www.example.com", false)]
    [InlineData("*.example.com", "example.com", true)]           // apex is in the cert SAN
    [InlineData("*.example.com", "a.example.com", true)]
    [InlineData("*.example.com", "a.b.example.com", false)]       // wildcard covers one level only
    [InlineData("*.example.com", "notexample.com", false)]
    [InlineData("*.example.com", "a.example.org", false)]
    [InlineData("*.example.com", "*.example.com", false)]         // CDN accelerated domains are concrete hosts
    [InlineData("example.com", "", false)]
    public void HostCoveredBy_is_accurate_for_wildcards(string domainName, string host, bool expected) =>
        Assert.Equal(expected, CertificateCdnService.HostCoveredBy(domainName, host));

    [Fact]
    public async Task UpdateCdnAsync_uses_the_explicit_config_over_the_bound_one()
    {
        var cdn = new FakeCdn
        {
            Domains = { ("example.com", "online", 1) },
            UpdateResult = { ("example.com", "success", "") },
        };
        var bound = Config();
        bound.Name = "bound-ak";
        var other = Config();
        other.Id = 2;
        other.Name = "other-ak";
        var svc = new CertificateCdnService(
            new CertificateSyncService(new PlatformRegistry(new[] { new OkScm() }), NullLogger<CertificateSyncService>.Instance),
            new PlatformRegistry(new[] { cdn }), NullLogger<CertificateCdnService>.Instance);
        var domain = Domain("example.com");
        domain.DnsAuthConfig = bound;
        var report = await svc.UpdateCdnAsync(Cert(), domain, other);
        Assert.True(report.Success);
        Assert.Equal(2, cdn.UsedConfig!.Id);
        Assert.Equal("other-ak", report.Args!["config_name"]);
    }

    [Fact]
    public async Task Hosting_failure_skips_cdn_steps()
    {
        var cert = Cert();
        cert.KeyPem = "";
        var svc = new CertificateCdnService(
            new CertificateSyncService(new PlatformRegistry(new[] { new OkScm() }), NullLogger<CertificateSyncService>.Instance),
            new PlatformRegistry(new[] { new FakeCdn() }), NullLogger<CertificateCdnService>.Instance);
        var report = await svc.UpdateCdnAsync(cert, Domain("example.com"));
        Assert.False(report.Success);
        Assert.Equal(SyncCodes.SyncCdn, report.Code);
        Assert.Equal(DnsCheckStatus.Skipped, report.Steps.First(s => s.Code == SyncCodes.StepCdnMatch).Status);
        Assert.Equal(DnsCheckStatus.Skipped, report.Steps.First(s => s.Code == SyncCodes.StepCdnHttps).Status);
    }

    [Fact]
    public async Task Empty_cdn_stops_at_match_step()
    {
        var cdn = new FakeCdn();
        var report = await Svc(cdn).UpdateCdnAsync(Cert(), Domain("example.com"));
        var match = report.Steps.First(s => s.Code == SyncCodes.StepCdnMatch);
        Assert.Equal(DnsCheckStatus.Failed, match.Status);
        Assert.Equal("no-cdn-domain", match.Args!["reason"]);
        Assert.Equal("example.com", match.Args["domain"]);
        Assert.Equal("huaweicloud", report.Args["provider_key"]);
        Assert.Equal(DnsCheckStatus.Skipped, report.Steps.First(s => s.Code == SyncCodes.StepCdnHttps).Status);
        Assert.Equal(0, cdn.UpdatedHosts?.Count ?? 0);
    }

    [Fact]
    public async Task No_coverage_reports_the_existing_cdn_domains_with_status()
    {
        var cdn = new FakeCdn
        {
            Domains = new List<(string, string, int)> { ("deep.a.example.com", "running", 0), ("other.org", "running", 1) },
        };
        var report = await Svc(cdn).UpdateCdnAsync(Cert(), Domain("*.example.com"));
        var match = report.Steps.First(s => s.Code == SyncCodes.StepCdnMatch);
        Assert.Equal(DnsCheckStatus.Failed, match.Status);
        Assert.Equal("no-cdn-domain", match.Args!["reason"]);
        Assert.Equal("2", match.Args["total"]);
        Assert.Contains("deep.a.example.com(running)", match.Args["cdn_hosts"]);
        Assert.Equal("*.example.com", match.Args["domain"]);
        Assert.Equal(DnsCheckStatus.Skipped, report.Steps.First(s => s.Code == SyncCodes.StepCdnHttps).Status);
    }

    [Fact]
    public async Task Https_off_domain_is_discovered_enabled_and_bound()
    {
        // the case the HTTPS-info API could never see: a running domain with the HTTPS switch off
        var cdn = new FakeCdn
        {
            Domains = new List<(string, string, int)> { ("a.example.com", "running", 0), ("deep.a.example.com", "running", 0), ("other.org", "running", 0) },
            UpdateResult = new List<(string, string, string)> { ("a.example.com", "success", "") },
        };
        var report = await Svc(cdn).UpdateCdnAsync(Cert(), Domain("*.example.com"));
        Assert.Equal(new[] { "a.example.com" }, cdn.UpdatedHosts);
        Assert.Equal("certowl-wildcard-example.com", cdn.UpdatedCertName);
        var match = report.Steps.First(s => s.Code == SyncCodes.StepCdnMatch);
        Assert.Contains("a.example.com*", match.Args!["hosts"]); // * marks HTTPS-off in the report
        Assert.DoesNotContain("*", cdn.UpdatedHosts![0]); // binding uses the plain name
        Assert.Equal("id-1", cdn.UpdatedScmCertId); // binding must carry the SCM id from the import step
        Assert.Equal(DnsCheckStatus.Passed, report.Steps.First(s => s.Code == SyncCodes.StepCdnHttps).Status);
        Assert.True(report.Success);
    }

    [Fact]
    public async Task Online_is_a_serving_status_and_binds()
    {
        // live-verified: v1.0 ListDomains reports serving domains as online, not running
        var cdn = new FakeCdn
        {
            Domains = new List<(string, string, int)> { ("aa.test.q32.top", "online", 0) },
            UpdateResult = new List<(string, string, string)> { ("aa.test.q32.top", "success", "") },
        };
        var report = await Svc(cdn).UpdateCdnAsync(Cert(), Domain("*.test.q32.top"));
        Assert.Equal(new[] { "aa.test.q32.top" }, cdn.UpdatedHosts);
        Assert.Equal("id-1", cdn.UpdatedScmCertId);
        Assert.Equal(DnsCheckStatus.Passed, report.Steps.First(s => s.Code == SyncCodes.StepCdnMatch).Status);
        Assert.True(report.Success);
    }

    [Fact]
    public async Task Covered_domain_not_running_is_reported_and_not_bound()
    {
        var cdn = new FakeCdn { Domains = new List<(string, string, int)> { ("example.com", "stopped", 0) } };
        var report = await Svc(cdn).UpdateCdnAsync(Cert(), Domain("example.com"));
        var match = report.Steps.First(s => s.Code == SyncCodes.StepCdnMatch);
        Assert.Equal(DnsCheckStatus.Failed, match.Status);
        Assert.Equal("not-running", match.Args!["reason"]);
        Assert.Contains("example.com(stopped)", match.Args["cdn_hosts"]);
        Assert.Equal(0, cdn.UpdatedHosts?.Count ?? 0);
    }

    [Fact]
    public async Task Per_domain_failure_is_reported_with_reason()
    {
        var cdn = new FakeCdn
        {
            Domains = new List<(string, string, int)> { ("example.com", "running", 1) },
            UpdateResult = new List<(string, string, string)> { ("example.com", "failed", "cert name not found") },
        };
        var report = await Svc(cdn).UpdateCdnAsync(Cert(), Domain("example.com"));
        var https = report.Steps.First(s => s.Code == SyncCodes.StepCdnHttps);
        Assert.Equal(DnsCheckStatus.Failed, https.Status);
        Assert.Contains("cert name not found", https.Args!["failed"]);
        Assert.False(report.Success);
    }

    [Fact]
    public async Task Match_query_network_failure_reports_cdn_endpoints()
    {
        var cdn = new FakeCdn { MatchThrows = new HttpRequestException("connect timed out (cdn.myhuaweicloud.com:443)") };
        var report = await Svc(cdn).UpdateCdnAsync(Cert(), Domain("example.com"));
        var match = report.Steps.First(s => s.Code == SyncCodes.StepCdnMatch);
        Assert.Equal(DnsCheckCodes.ErrNetwork, match.Args!["error_code"]);
        Assert.Contains("cdn.myhuaweicloud.com", match.Args["endpoints"]);
    }

    [Fact]
    public async Task Match_query_403_reports_cdn_grant()
    {
        var cdn = new FakeCdn
        {
            MatchThrows = new HuaweiCloud.SDK.Core.ServiceResponseException(403, new HuaweiCloud.SDK.Core.SdkError
            {
                ErrorCode = "APIGW.0301",
                ErrorMsg = "not authorized to perform: cdn:configuration:queryDomainList on resource: *",
            }),
        };
        var report = await Svc(cdn).UpdateCdnAsync(Cert(), Domain("example.com"));
        var match = report.Steps.First(s => s.Code == SyncCodes.StepCdnMatch);
        Assert.Equal(DnsCheckCodes.ErrHttpForbidden, match.Args!["error_code"]);
        Assert.Equal("cdn:configuration:queryDomainList", match.Args["action"]);
    }
}
