using System.Net.Http;
using System.Threading;
using System.Threading.Tasks;
using CertOwl.Models;
using CertOwl.Services;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CertOwl.Tests;

/// <summary>CDN update tests: wildcard-accurate host matching and the step flow.</summary>
public class CdnTests
{
    private sealed class OkScm : IScmClient
    {
        public Task<IReadOnlyList<(string Id, string Name)>> ListAsync(DnsAuthConfig credential, CancellationToken ct = default) =>
            Task.FromResult((IReadOnlyList<(string Id, string Name)>)new List<(string, string)>());
        public Task<string> ImportAsync(DnsAuthConfig credential, string name, string certPem, string keyPem, string chainPem, CancellationToken ct = default) =>
            Task.FromResult("id-1");
        public Task DeleteAsync(DnsAuthConfig credential, string id, CancellationToken ct = default) => Task.CompletedTask;
    }

    private sealed class FakeCdn : ICdnClient
    {
        public List<string> Matched { get; set; } = new();
        public Exception? MatchThrows { get; set; }
        public Exception? UpdateThrows { get; set; }
        public List<(string Domain, string Status, string Reason)> UpdateResult { get; set; } = new();
        public List<string>? UpdatedHosts { get; private set; }
        public string? UpdatedCertName { get; private set; }

        public Task<IReadOnlyList<string>> QueryMatchedHostsAsync(DnsAuthConfig credential, string certName, CancellationToken ct = default)
        {
            if (MatchThrows != null) throw MatchThrows;
            return Task.FromResult((IReadOnlyList<string>)Matched);
        }

        public Task<IReadOnlyList<(string Domain, string Status, string Reason)>> UpdateHttpsCertificateAsync(DnsAuthConfig credential, IReadOnlyList<string> hosts, string certName, CancellationToken ct = default)
        {
            if (UpdateThrows != null) throw UpdateThrows;
            UpdatedHosts = hosts.ToList();
            UpdatedCertName = certName;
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
        new(new CertificateSyncService(new OkScm(), NullLogger<CertificateSyncService>.Instance), cdn, NullLogger<CertificateCdnService>.Instance);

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
    public async Task Hosting_failure_skips_cdn_steps()
    {
        var cert = Cert();
        cert.KeyPem = "";
        var svc = new CertificateCdnService(
            new CertificateSyncService(new OkScm(), NullLogger<CertificateSyncService>.Instance),
            new FakeCdn(), NullLogger<CertificateCdnService>.Instance);
        var report = await svc.UpdateCdnAsync(cert, Domain("example.com"));
        Assert.False(report.Success);
        Assert.Equal(SyncCodes.SyncCdn, report.Code);
        Assert.Equal(DnsCheckStatus.Skipped, report.Steps.First(s => s.Code == SyncCodes.StepCdnMatch).Status);
        Assert.Equal(DnsCheckStatus.Skipped, report.Steps.First(s => s.Code == SyncCodes.StepCdnHttps).Status);
    }

    [Fact]
    public async Task No_matched_host_stops_at_match_step()
    {
        var cdn = new FakeCdn { Matched = new List<string>() };
        var report = await Svc(cdn).UpdateCdnAsync(Cert(), Domain("example.com"));
        var match = report.Steps.First(s => s.Code == SyncCodes.StepCdnMatch);
        Assert.Equal(DnsCheckStatus.Failed, match.Status);
        Assert.Equal("no-binding", match.Args!["reason"]);
        Assert.Equal("example.com", match.Args["domain"]);
        Assert.Equal(DnsCheckStatus.Skipped, report.Steps.First(s => s.Code == SyncCodes.StepCdnHttps).Status);
        Assert.Equal(0, cdn.UpdatedHosts?.Count ?? 0);
    }

    [Fact]
    public async Task All_matches_filtered_out_reports_no_covered_host_with_count()
    {
        var cdn = new FakeCdn { Matched = new List<string> { "deep.a.example.com", "other.org" } };
        var report = await Svc(cdn).UpdateCdnAsync(Cert(), Domain("*.example.com"));
        var match = report.Steps.First(s => s.Code == SyncCodes.StepCdnMatch);
        Assert.Equal(DnsCheckStatus.Failed, match.Status);
        Assert.Equal("no-covered-host", match.Args!["reason"]);
        Assert.Equal("2", match.Args["matched"]);
        Assert.Equal("*.example.com", match.Args["domain"]);
        Assert.Equal(DnsCheckStatus.Skipped, report.Steps.First(s => s.Code == SyncCodes.StepCdnHttps).Status);
    }

    [Fact]
    public async Task Wildcard_matches_only_covered_hosts_and_binds()
    {
        var cdn = new FakeCdn
        {
            Matched = new List<string> { "a.example.com", "deep.a.example.com", "other.org" },
            UpdateResult = new List<(string, string, string)> { ("a.example.com", "success", "") },
        };
        var report = await Svc(cdn).UpdateCdnAsync(Cert(), Domain("*.example.com"));
        Assert.Equal(new[] { "a.example.com" }, cdn.UpdatedHosts);
        Assert.Equal("certowl-wildcard-example.com", cdn.UpdatedCertName);
        var https = report.Steps.First(s => s.Code == SyncCodes.StepCdnHttps);
        Assert.Equal(DnsCheckStatus.Passed, https.Status);
        Assert.True(report.Success);
    }

    [Fact]
    public async Task Per_domain_failure_is_reported_with_reason()
    {
        var cdn = new FakeCdn
        {
            Matched = new List<string> { "example.com" },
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
        Assert.Equal(DnsCheckCodes.ErrNetwork, match.Args!["errorCode"]);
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
        Assert.Equal(DnsCheckCodes.ErrHttpForbidden, match.Args!["errorCode"]);
        Assert.Equal("cdn:configuration:queryDomainList", match.Args["action"]);
    }
}
