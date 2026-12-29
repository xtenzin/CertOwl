using CertOwl.CloudPlatforms.HuaweiCloud;
using CertOwl.Core;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using CertOwl.Services;
using HuaweiCloud.SDK.Core;
using Xunit;

namespace CertOwl.Tests;

/// <summary>DNS check feature: Huawei Cloud zone lookup, name normalization, error-code mapping, and provider dispatch in DnsCheckService.</summary>
public class DnsCheckTests
{
    private const string Denied =
        "User: iam::123:user:dns-mg is not authorized to perform: dns:zone:list on resource: dns::123:zone:* because no identity-based policy allows the dns:zone:list action";

    [Theory]
    [InlineData("example.com", new[] { "example.com" })]
    [InlineData("test.example.com", new[] { "test.example.com", "example.com" })]
    [InlineData("*.a.test.example.com.", new[] { "a.test.example.com", "test.example.com", "example.com" })]
    [InlineData(" Test.Example.com ", new[] { "Test.Example.com", "Example.com" })]
    public void D1_ZoneCandidates_WalksUpToRootDomain(string domain, string[] expected)
    {
        Assert.Equal(expected, DomainNames.ZoneCandidates(domain));
    }

    [Fact]
    public void D2_NameHelpers_IgnoreTrailingDotAndCase()
    {
        Assert.Equal("_acme-challenge.example.com.", HuaweiCloudDnsProvider.Fqdn("_acme-challenge.example.com"));
        Assert.Equal("_acme-challenge.example.com.", HuaweiCloudDnsProvider.Fqdn("_acme-challenge.example.com."));
        Assert.True(DomainNames.SameName("Example.com.", "example.com"));
        Assert.False(DomainNames.SameName("test.example.com.", "example.com"));
        Assert.False(DomainNames.SameName(null, "example.com"));
        Assert.Equal("\"abc\"", HuaweiCloudDnsProvider.QuoteTxt("abc"));
        Assert.Equal("\"abc\"", HuaweiCloudDnsProvider.QuoteTxt("\"abc\""));
    }

    [Fact]
    public void D3_DescribeError_403_NamesDeniedActionAndZoneWildcard()
    {
        var e = new ClientRequestException(403, new SdkError("DNS.1802", Denied, "rid"));
        var (code, args) = HuaweiCloudDnsProvider.DescribeError(e, "cn-north-4", "dns:recordset:list");
        Assert.Equal(DnsCheckCodes.ErrHttpForbidden, code);
        Assert.Equal(code, args["error_code"]);
        Assert.Equal("403", args["http_status"]);
        Assert.Equal("DNS.1802", args["provider_error_code"]);
        Assert.Equal("dns:zone:list", args["action"]);
        Assert.Equal("true", args["scope_all"]);
        Assert.Contains("not authorized", args["error_detail"]);
    }

    [Fact]
    public void D4_DescribeError_403_WithoutActionInMessage_FallsBackToExpected()
    {
        var e = new ClientRequestException(403, new SdkError("DNS.0030", "forbidden", "rid"));
        var (code, args) = HuaweiCloudDnsProvider.DescribeError(e, "cn-north-4", "dns:recordset:create");
        Assert.Equal(DnsCheckCodes.ErrHttpForbidden, code);
        Assert.Equal("dns:recordset:create", args["action"]);
        Assert.False(args.ContainsKey("scope_all"));
    }

    [Fact]
    public void D5_DescribeError_AuthFailures_DistinguishWrongSecretFromUnknownAk()
    {
        var wrongSk = new SdkException("Failed to get project id of region 'cn-north-4', Incorrect IAM authentication information: verify ak sk signature failed, canonical_request: GET /v3/projects secret-ish");
        var (code, args) = HuaweiCloudDnsProvider.DescribeError(wrongSk, "cn-north-4", null);
        Assert.Equal(DnsCheckCodes.ErrCredential, code);
        Assert.Equal("sk", args["cause"]);
        Assert.DoesNotContain("canonical_request", args["error_detail"]);
        Assert.DoesNotContain("secret-ish", args["error_detail"]);

        var unknownAk = new SdkException("Failed to get project id of region 'cn-north-4', Incorrect IAM authentication information: Unauthorized");
        Assert.Equal("ak", HuaweiCloudDnsProvider.DescribeError(unknownAk, "cn-north-4", null).Args["cause"]);
    }

    [Fact]
    public void D6_DescribeError_RegionAndNetwork()
    {
        var region = new ArgumentException("region id 'beijing' is not in the following supported regions of service 'DNS': [cn-north-4]");
        var (regionCode, regionArgs) = HuaweiCloudDnsProvider.DescribeError(region, "beijing", null);
        Assert.Equal(DnsCheckCodes.ErrRegionUnsupported, regionCode);
        Assert.Equal("beijing", regionArgs["region"]);

        var net = new HostUnreachableException("No such host is known");
        var (netCode, netArgs) = HuaweiCloudDnsProvider.DescribeError(net, "cn-north-4", null);
        Assert.Equal(DnsCheckCodes.ErrNetwork, netCode);
        Assert.Contains("dns.cn-north-4.myhuaweicloud.com", netArgs["endpoints"]);
    }

    [Fact]
    public async Task D7_CheckCredential_EmptyRegion_FailsWithoutThrowing()
    {
        var provider = new HuaweiCloudDnsProvider(Microsoft.Extensions.Logging.Abstractions.NullLogger<HuaweiCloudDnsProvider>.Instance);
        var report = await provider.CheckCredentialAsync(new DnsAuthConfig { ProviderType = "huaweicloud", AccessKeyId = "ak", AccessKeySecret = "sk", Region = "" });
        Assert.False(report.Success);
        Assert.Equal(DnsCheckCodes.StepRegion, report.Steps[0].Code);
        Assert.Equal(DnsCheckStatus.Failed, report.Steps[0].Status);
        Assert.Equal(DnsCheckCodes.ErrState, report.Steps[0].Args!["error_code"]);
        Assert.Contains("region", report.Steps[0].Args!["error_detail"]);
        Assert.Equal(DnsCheckCodes.StepAkAuth, report.Steps[1].Code);
        Assert.Equal(DnsCheckStatus.Skipped, report.Steps[1].Status);
    }

    [Fact]
    public async Task D8_Service_UnknownProvider_ReturnsFailedReport()
    {
        var svc = new DnsCheckService(new PlatformRegistry(Array.Empty<IDnsProvider>()));
        var report = await svc.CheckCredentialAsync(new DnsAuthConfig { Id = 7, ProviderType = "aliyun" });
        Assert.False(report.Success);
        Assert.Equal(DnsCheckCodes.CheckCredential, report.Code);
        Assert.Equal("#7", report.Args!["config_name"]);
        var step = report.Steps.Single();
        Assert.Equal(DnsCheckCodes.StepProvider, step.Code);
        Assert.Equal("aliyun", step.Args!["provider_key"]);
        Assert.Equal("Alibaba Cloud", step.Args["provider"]);
    }

    [Fact]
    public async Task D9_Service_PassesBaseDomainToProviderAndSetsCodeArgs()
    {
        var fake = new RecordingProvider();
        var svc = new DnsCheckService(new PlatformRegistry(new IDnsProvider[] { fake }));
        var config = new DnsAuthConfig { Id = 2, Name = "华为主域", ProviderType = "huaweicloud" };
        var report = await svc.CheckDomainAsync(new Domain { Name = "*.test.example.com", DnsAuthConfig = config });
        Assert.Equal("test.example.com", fake.LastDomain);
        Assert.True(report.Success);
        Assert.Equal(DnsCheckCodes.CheckDomain, report.Code);
        Assert.Equal("*.test.example.com", report.Args!["domain"]);
        Assert.Equal("华为主域", report.Args["config_name"]);
    }

    [Fact]
    public async Task D10_Service_DomainWithoutDnsConfig_ReturnsFailedReport()
    {
        var svc = new DnsCheckService(new PlatformRegistry(new IDnsProvider[] { new RecordingProvider() }));
        var report = await svc.CheckDomainAsync(new Domain { Name = "example.com", DnsAuthConfig = null! });
        Assert.False(report.Success);
        Assert.Equal(DnsCheckCodes.CheckDomain, report.Code);
        Assert.Equal(DnsCheckCodes.StepDnsConfig, report.Steps.Single().Code);
        Assert.Equal(DnsCheckStatus.Failed, report.Steps.Single().Status);
    }

    /// <summary>Fake provider that records call arguments; shared by page tests and service tests.</summary>
    internal sealed class RecordingProvider : IDnsProvider
    {
        public string? LastDomain { get; private set; }
        public string ProviderType => "huaweicloud";
        public Task AddTxtAsync(string domain, string recordName, string value, DnsAuthConfig credential, CancellationToken ct = default) => Task.CompletedTask;
        public Task RemoveTxtAsync(string domain, string recordName, string value, DnsAuthConfig credential, CancellationToken ct = default) => Task.CompletedTask;

        public Task<DnsCheckReport> CheckCredentialAsync(DnsAuthConfig credential, CancellationToken ct = default) =>
            Task.FromResult(new DnsCheckReport(string.Empty, new[] { new DnsCheckStep(DnsCheckCodes.StepAkAuth, DnsCheckStatus.Passed) }));

        public Task<DnsCheckReport> CheckDomainAsync(string domain, DnsAuthConfig credential, CancellationToken ct = default)
        {
            LastDomain = domain;
            return Task.FromResult(new DnsCheckReport(string.Empty, new[]
            {
                new DnsCheckStep(DnsCheckCodes.StepZoneFind, DnsCheckStatus.Passed),
                new DnsCheckStep(DnsCheckCodes.StepTxtAdd, DnsCheckStatus.Passed),
            }));
        }
    }
}
