using CertOwl.CloudPlatforms.Aliyun;
using CertOwl.CloudPlatforms.HuaweiCloud;
using CertOwl.CloudPlatforms.TencentCloud;
using CertOwl.Core;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using CertOwl.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using TencentCloud.Common;
using TencentCloud.Dnspod.V20210323.Models;

namespace CertOwl.Tests;

public class TencentCloudDnsProviderTests
{
    // Recording fake for the SDK seam: captures every request, replays scripted responses,
    // can raise provider-shaped exceptions.
    private sealed class FakeDnspod
    {
        public List<object> Sent { get; } = new();
        public List<string> DomainNames { get; set; } = new() { "example.com" };
        public Func<DescribeRecordListRequest, RecordListItem[]> Responder { get; set; } = _ => Array.Empty<RecordListItem>();
        public Exception? ThrowOn { get; set; }
        public Type? ThrowOnType { get; set; }
        // How many times ThrowOn fires before the fake recovers (default 1: it always throws).
        public int ThrowTimes { get; set; } = 1;
        private int thrown;
        public string AddedValue { get; private set; } = string.Empty;
        public string AddedSubDomain { get; private set; } = string.Empty;
        public List<ulong?> DeletedRecordIds { get; } = new();

        public Task<object> Handle(object request)
        {
            Sent.Add(request);
            if (ThrowOn != null && request.GetType() == ThrowOnType && thrown < ThrowTimes)
            {
                thrown++;
                throw ThrowOn;
            }
            switch (request)
            {
                case DescribeDomainListRequest d:
                    var domains = new DescribeDomainListResponse
                    {
                        DomainList = DomainNames
                            .Select(n => new DomainListItem { Name = n, DomainId = 1 })
                            .ToArray(),
                        DomainCountInfo = new DomainCountInfo { AllTotal = (ulong)DomainNames.Count },
                    };
                    return Task.FromResult<object>(domains);
                case DescribeRecordListRequest r:
                    return Task.FromResult<object>(new DescribeRecordListResponse
                    {
                        RecordList = Responder(r),
                        RecordCountInfo = new RecordCountInfo { TotalCount = 3 },
                    });
                case CreateRecordRequest c:
                    AddedValue = c.Value ?? string.Empty;
                    AddedSubDomain = c.SubDomain ?? string.Empty;
                    return Task.FromResult<object>(new CreateRecordResponse { RecordId = 42 });
                case DeleteRecordRequest del:
                    DeletedRecordIds.Add(del.RecordId);
                    return Task.FromResult<object>(new DeleteRecordResponse());
                default:
                    throw new InvalidOperationException($"unexpected request {request.GetType().Name}");
            }
        }

        public List<object> Of<T>() => Sent.Where(r => r is T).ToList();

        public static RecordListItem[] Rows(params (ulong Id, string Name, string Value)[] rows) =>
            rows.Select(r => new RecordListItem { RecordId = r.Id, Name = r.Name, Value = r.Value, Type = "TXT" }).ToArray();
    }

    private static TencentCloudDnsProvider Svc(FakeDnspod fake) =>
        new(NullLogger<TencentCloudDnsProvider>.Instance, fake.Handle);

    private static DnsAuthConfig Cred() =>
        new() { ProviderType = "tencentcloud", AccessKeyId = "sid-test", AccessKeySecret = "skey-test", Name = "t", Region = "" };

    private static DnsCheckStep? Step(DnsCheckReport report, string code) =>
        report.Steps.FirstOrDefault(s => s.Code == code);

    // T1: the instantiated ProviderType is "tencentcloud"
    [Fact]
    public void T1_ProviderType_ReturnsTencentcloud()
    {
        var provider = new TencentCloudDnsProvider(NullLogger<TencentCloudDnsProvider>.Instance);
        Assert.Equal("tencentcloud", provider.ProviderType);
    }

    // T2: SameValue tolerates quotes stored on the provider side
    [Fact]
    public void T2_SameValue_QuotedStored_Matches()
    {
        Assert.True(TencentCloudDnsProvider.SameValue("\"tok1\"", "tok1"));
        Assert.False(TencentCloudDnsProvider.SameValue("tok2", "tok1"));
    }

    // T3: signature failures map to credential errors with ak/sk distinguished
    [Fact]
    public void T3_DescribeError_AuthFailuresMapToCredential()
    {
        var (c1, a1) = TencentCloudDnsProvider.DescribeError(new TencentCloudSDKException("bad sign", "AuthFailure.SignatureDoesNotMatch", "req-1"), null, null);
        Assert.Equal(DnsCheckCodes.ErrCredential, c1);
        Assert.Equal("sk", a1["cause"]);
        var (c2, a2) = TencentCloudDnsProvider.DescribeError(new TencentCloudSDKException("no id", "AuthFailure.SecretIdNotFound", "req-2"), null, null);
        Assert.Equal(DnsCheckCodes.ErrCredential, c2);
        Assert.Equal("ak", a2["cause"]);
    }

    // T4: CAM denial maps to ERR.HTTP_FORBIDDEN with the grant hint
    [Fact]
    public void T4_DescribeError_UnauthorizedOperationMapsToForbidden()
    {
        var (code, args) = TencentCloudDnsProvider.DescribeError(new TencentCloudSDKException("denied", "UnauthorizedOperation", "req-3"), null, "dnspod:CreateRecord");
        Assert.Equal(DnsCheckCodes.ErrHttpForbidden, code);
        Assert.Equal("dnspod:CreateRecord", args["action"]);
    }

    // T5: a wrapped network failure maps to ERR.NETWORK with the endpoint hint
    [Fact]
    public void T5_DescribeError_NetworkInnerMapsToNetwork()
    {
        var inner = new System.Net.Http.HttpRequestException("connection refused");
        var ex = new TencentCloudSDKException("network down", inner);
        var (code, args) = TencentCloudDnsProvider.DescribeError(ex, null, null);
        Assert.Equal(DnsCheckCodes.ErrNetwork, code);
        Assert.Equal("dnspod.tencentcloudapi.com", args["endpoints"]);
    }

    // T6: business errors without special meaning map to ERR.HTTP
    [Fact]
    public void T6_DescribeError_GenericErrorMapsToHttp()
    {
        var (code, args) = TencentCloudDnsProvider.DescribeError(new TencentCloudSDKException("bad domain", "InvalidParameter", "req-4"), null, null);
        Assert.Equal(DnsCheckCodes.ErrHttp, code);
        Assert.Equal("InvalidParameter", args["provider_error_code"]);
    }

    // T7: zone-not-found state maps to ERR.STATE
    [Fact]
    public void T7_DescribeError_StateMapsToState()
    {
        var (code, args) = TencentCloudDnsProvider.DescribeError(new InvalidOperationException("no zone"), null, null);
        Assert.Equal(DnsCheckCodes.ErrState, code);
        Assert.Equal("no zone", args["error_detail"]);
    }

    // T8: AddTxtAsync inserts a row with zone + subdomain prefix + single value, TTL 600, default line
    [Fact]
    public async Task T8_AddTxt_AbsentValue_InsertsSingleRow()
    {
        var fake = new FakeDnspod { Responder = _ => FakeDnspod.Rows((7, "_acme-challenge.www.example.com", "old")) };
        await Svc(fake).AddTxtAsync("www.example.com", "_acme-challenge.www.example.com", "tok", Cred());
        var adds = fake.Of<CreateRecordRequest>().Cast<CreateRecordRequest>().ToList();
        var add = Assert.Single(adds);
        Assert.Equal("example.com", add.Domain);
        Assert.Equal("_acme-challenge.www", add.SubDomain);
        Assert.Equal("TXT", add.RecordType);
        Assert.Equal("tok", add.Value);
        Assert.Equal((ulong?)600, add.TTL);
        Assert.Equal("默认", add.RecordLine);
    }

    // T9: AddTxtAsync is a no-op when a row already carries the value
    [Fact]
    public async Task T9_AddTxt_ValuePresent_NoWrite()
    {
        var fake = new FakeDnspod { Responder = _ => FakeDnspod.Rows((7, "_acme-challenge.www", "tok")) };
        await Svc(fake).AddTxtAsync("www.example.com", "_acme-challenge.www.example.com", "tok", Cred());
        Assert.Empty(fake.Of<CreateRecordRequest>());
    }

    // T10: RemoveTxtAsync deletes exactly the rows carrying the value
    [Fact]
    public async Task T10_RemoveTxt_DeletesOnlyMatchingRows()
    {
        var fake = new FakeDnspod
        {
            Responder = _ => FakeDnspod.Rows(
                (1, "_acme-challenge.www", "tok"),
                (2, "_acme-challenge.www", "other"),
                (3, "_acme-challenge.www", "tok")),
        };
        await Svc(fake).RemoveTxtAsync("www.example.com", "_acme-challenge.www.example.com", "tok", Cred());
        Assert.Equal(new ulong?[] { 1, 3 }, fake.DeletedRecordIds);
    }

    // T11: row lookup ignores sibling host records the Subdomain filter could drag in (DNSPod reports rows by host record)
    [Fact]
    public async Task T11_RemoveTxt_ForeignNameFromFilter_NotDeleted()
    {
        var fake = new FakeDnspod
        {
            Responder = _ => FakeDnspod.Rows(
                (1, "_acme-challenge.shop", "tok"),
                (2, "_acme-challenge.www", "tok")),
        };
        await Svc(fake).RemoveTxtAsync("www.example.com", "_acme-challenge.www.example.com", "tok", Cred());
        Assert.Equal(new ulong?[] { 2 }, fake.DeletedRecordIds);
    }

    // T12: CheckCredentialAsync passes when the identity call succeeds
    [Fact]
    public async Task T12_CheckCredential_Ok_Passes()
    {
        var report = await Svc(new FakeDnspod()).CheckCredentialAsync(Cred());
        Assert.Equal(DnsCheckStatus.Passed, Step(report, DnsCheckCodes.StepAkAuth)!.Status);
    }

    // T13: CheckCredentialAsync treats CAM denial as a valid identity and names the missing grant
    [Fact]
    public async Task T13_CheckCredential_Unauthorized_PassesWithMissingAction()
    {
        var fake = new FakeDnspod { ThrowOn = new TencentCloudSDKException("denied", "UnauthorizedOperation", "req-5"), ThrowOnType = typeof(DescribeDomainListRequest) };
        var step = Step(await Svc(fake).CheckCredentialAsync(Cred()), DnsCheckCodes.StepAkAuth);
        Assert.Equal(DnsCheckStatus.Passed, step!.Status);
        Assert.Equal("dnspod:DescribeDomainList", step.Args!["missing_action"]);
    }

    // T14: CheckCredentialAsync fails on a bad key
    [Fact]
    public async Task T14_CheckCredential_BadKey_Fails()
    {
        var fake = new FakeDnspod { ThrowOn = new TencentCloudSDKException("no id", "AuthFailure.SecretIdNotFound", "req-6"), ThrowOnType = typeof(DescribeDomainListRequest) };
        var step = Step(await Svc(fake).CheckCredentialAsync(Cred()), DnsCheckCodes.StepAkAuth);
        Assert.Equal(DnsCheckStatus.Failed, step!.Status);
        Assert.Equal(DnsCheckCodes.ErrCredential, step.Args!["error_code"]);
    }

    // T15: CheckDomainAsync happy path: all five steps pass
    [Fact]
    public async Task T15_CheckDomain_HappyPath_AllPassed()
    {
        var fake = new FakeDnspod();
        // the find step must see the value the add step wrote; DNSPod reports rows by host record
        fake.Responder = r => FakeDnspod.Rows((42, r.Subdomain, fake.AddedValue));
        var report = await Svc(fake).CheckDomainAsync("www.example.com", Cred());
        Assert.Equal(DnsCheckStatus.Passed, Step(report, DnsCheckCodes.StepZoneFind)!.Status);
        Assert.Equal("example.com", Step(report, DnsCheckCodes.StepZoneFind)!.Args!["zone_name"]);
        Assert.Equal(DnsCheckStatus.Passed, Step(report, DnsCheckCodes.StepRecordList)!.Status);
        Assert.Equal(DnsCheckStatus.Passed, Step(report, DnsCheckCodes.StepTxtAdd)!.Status);
        Assert.Equal(DnsCheckStatus.Passed, Step(report, DnsCheckCodes.StepTxtFind)!.Status);
        Assert.Equal(DnsCheckStatus.Passed, Step(report, DnsCheckCodes.StepTxtDelete)!.Status);
        Assert.Equal(new ulong?[] { 42 }, fake.DeletedRecordIds);
        Assert.Equal("默认", Assert.Single(fake.Of<CreateRecordRequest>().Cast<CreateRecordRequest>()).RecordLine);
    }

    // T16: CheckDomainAsync reports the zone miss with the tried candidates and skips the rest
    [Fact]
    public async Task T16_CheckDomain_ZoneMissing_FailsZoneSkipsRest()
    {
        var fake = new FakeDnspod { DomainNames = new List<string>() };
        var report = await Svc(fake).CheckDomainAsync("www.example.com", Cred());
        var zone = Step(report, DnsCheckCodes.StepZoneFind)!;
        Assert.Equal(DnsCheckStatus.Failed, zone.Status);
        Assert.Contains("example.com", zone.Args!["tried"]);
        Assert.Equal(DnsCheckStatus.Skipped, Step(report, DnsCheckCodes.StepTxtAdd)!.Status);
        Assert.Equal(DnsCheckStatus.Skipped, Step(report, DnsCheckCodes.StepTxtDelete)!.Status);
    }

    // T17: CheckDomainAsync skips find/delete when the test row cannot be written
    [Fact]
    public async Task T17_CheckDomain_AddFails_SkipsFindAndDelete()
    {
        var fake = new FakeDnspod { ThrowOn = new TencentCloudSDKException("denied", "UnauthorizedOperation", "req-7"), ThrowOnType = typeof(CreateRecordRequest) };
        var report = await Svc(fake).CheckDomainAsync("www.example.com", Cred());
        var add = Step(report, DnsCheckCodes.StepTxtAdd)!;
        Assert.Equal(DnsCheckStatus.Failed, add.Status);
        Assert.Equal("dnspod:CreateRecord", add.Args!["action"]);
        Assert.Equal(DnsCheckStatus.Skipped, Step(report, DnsCheckCodes.StepTxtFind)!.Status);
        Assert.Equal(DnsCheckStatus.Skipped, Step(report, DnsCheckCodes.StepTxtDelete)!.Status);
    }

    // T18: CheckDomainAsync flags a leftover test row when delete is denied
    [Fact]
    public async Task T18_CheckDomain_DeleteFails_FailsDeleteStep()
    {
        var fake = new FakeDnspod
        {
            ThrowOn = new TencentCloudSDKException("denied", "UnauthorizedOperation", "req-8"),
            ThrowOnType = typeof(DeleteRecordRequest),
        };
        fake.Responder = r => FakeDnspod.Rows((42, r.Subdomain, fake.AddedValue));
        var report = await Svc(fake).CheckDomainAsync("www.example.com", Cred());
        var del = Step(report, DnsCheckCodes.StepTxtDelete)!;
        Assert.Equal(DnsCheckStatus.Failed, del.Status);
        Assert.Equal(DnsCheckCodes.ErrHttpForbidden, del.Args!["error_code"]);
        Assert.StartsWith("_certowl-check-", del.Args["record"]);
    }

    // T19: the zone lookup walks candidates longest-first, so a hosted subdomain zone wins
    [Fact]
    public async Task T19_CheckDomain_SubdomainZone_WinsOverParent()
    {
        var fake = new FakeDnspod { DomainNames = new List<string> { "shop.example.com" } };
        var report = await Svc(fake).CheckDomainAsync("www.shop.example.com", Cred());
        Assert.Equal("shop.example.com", Step(report, DnsCheckCodes.StepZoneFind)!.Args!["zone_name"]);
    }

    // T20: DI registers all three providers; the caller resolves by ProviderType
    [Fact]
    public void T20_DI_RegistersProvidersResolvableByType()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<IDnsProvider, HuaweiCloudDnsProvider>();
        services.AddScoped<IDnsProvider, AliyunDnsProvider>();
        services.AddScoped<IDnsProvider, TencentCloudDnsProvider>();
        var sp = services.BuildServiceProvider();
        var list = sp.GetServices<IDnsProvider>().ToList();
        Assert.Equal(3, list.Count);
        Assert.Contains(list, p => p.ProviderType == "huaweicloud");
        Assert.Contains(list, p => p.ProviderType == "aliyun");
        Assert.Contains(list, p => p.ProviderType == "tencentcloud");
    }

    // T21: the find step re-queries when a just-written row is not visible yet (eventual consistency)
    [Fact]
    public async Task T21_CheckDomain_FindLagsFirstLook_RetriesAndPasses()
    {
        var fake = new FakeDnspod();
        var lookups = 0;
        fake.Responder = r =>
        {
            if (r.Subdomain == null || !r.Subdomain.StartsWith("_certowl-check"))
                return Array.Empty<RecordListItem>();
            return ++lookups == 1
                ? Array.Empty<RecordListItem>()
                : FakeDnspod.Rows((42, r.Subdomain, fake.AddedValue));
        };
        var delays = 0;
        var svc = Svc(fake);
        svc.RetryDelay = (_, _) => { delays++; return Task.CompletedTask; };
        var report = await svc.CheckDomainAsync("www.example.com", Cred());
        Assert.Equal(DnsCheckStatus.Passed, Step(report, DnsCheckCodes.StepTxtFind)!.Status);
        Assert.Equal(1, delays);
    }

    // T22: the find step fails only after exhausting the retries
    [Fact]
    public async Task T22_CheckDomain_FindNeverVisible_FailsAfterRetries()
    {
        var fake = new FakeDnspod { Responder = _ => Array.Empty<RecordListItem>() };
        var delays = 0;
        var svc = Svc(fake);
        svc.RetryDelay = (_, _) => { delays++; return Task.CompletedTask; };
        var report = await svc.CheckDomainAsync("www.example.com", Cred());
        Assert.Equal(DnsCheckStatus.Failed, Step(report, DnsCheckCodes.StepTxtFind)!.Status);
        Assert.Equal(2, delays);
    }


    // T23: a transient network drop (SDK exception without ErrorCode) is retried, not surfaced
    [Fact]
    public async Task T23_CheckCredential_TransientNetwork_RetriesThenPasses()
    {
        var fake = new FakeDnspod
        {
            ThrowOn = new TencentCloudSDKException("API request failed", new HttpRequestException("ssl drop")),
            ThrowOnType = typeof(DescribeDomainListRequest),
            ThrowTimes = 2,
        };
        var svc = Svc(fake);
        svc.RetryDelay = (_, _) => Task.CompletedTask;
        var step = Step(await svc.CheckCredentialAsync(Cred()), DnsCheckCodes.StepAkAuth)!;
        Assert.Equal(DnsCheckStatus.Passed, step.Status);
        Assert.Equal(3, fake.Of<DescribeDomainListRequest>().Count);
    }

    // T24: when the retries are exhausted the network failure still surfaces as a failure
    [Fact]
    public async Task T24_CheckCredential_NetworkDown_FailsAfterRetries()
    {
        var fake = new FakeDnspod
        {
            ThrowOn = new TencentCloudSDKException("API request failed", new HttpRequestException("ssl drop")),
            ThrowOnType = typeof(DescribeDomainListRequest),
            ThrowTimes = 99,
        };
        var svc = Svc(fake);
        svc.RetryDelay = (_, _) => Task.CompletedTask;
        var step = Step(await svc.CheckCredentialAsync(Cred()), DnsCheckCodes.StepAkAuth)!;
        Assert.Equal(DnsCheckStatus.Failed, step.Status);
        Assert.Equal(3, fake.Of<DescribeDomainListRequest>().Count);
    }


    // T25: DNSPod answers a host record with no rows as a business error; the lookup reads it as empty
    [Fact]
    public async Task T25_AddTxt_NoDataRowError_TreatedAsEmptyAndInserts()
    {
        var fake = new FakeDnspod
        {
            ThrowOn = new TencentCloudSDKException("记录列表为空。", "ResourceNotFound.NoDataOfRecord", "req-9"),
            ThrowOnType = typeof(DescribeRecordListRequest),
        };
        await Svc(fake).AddTxtAsync("www.example.com", "_acme-challenge.www.example.com", "tok", Cred());
        var add = Assert.Single(fake.Of<CreateRecordRequest>().Cast<CreateRecordRequest>());
        Assert.Equal("tok", add.Value);
        Assert.Equal("_acme-challenge.www", add.SubDomain);
    }

}
