using Aliyun.Acs.Alidns.Model.V20150109;
using Aliyun.Acs.Core;
using Aliyun.Acs.Core.Exceptions;
using Aliyun.Acs.Core.Http;
using CertOwl.CloudPlatforms.Aliyun;
using CertOwl.CloudPlatforms.HuaweiCloud;
using CertOwl.Core;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using CertOwl.Services;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CertOwl.Tests;

public class AliyunDnsProviderTests
{
    // Recording fake for the SDK seam: captures every request, replays scripted responses,
    // can raise provider-shaped exceptions.
    private sealed class FakeAlidns
    {
        public List<HttpRequest> Sent { get; } = new();
        public List<string> DomainNames { get; set; } = new() { "example.com" };
        public Func<DescribeDomainRecordsRequest, DescribeDomainRecordsResponse> RecResponder { get; set; }
            = _ => new DescribeDomainRecordsResponse { TotalCount = 3, PageSize = 20, PageNumber = 1 };
        public Exception? ThrowOn { get; set; }
        public Type? ThrowOnType { get; set; }
        public string AddedValue { get; private set; } = string.Empty;
        public string DeletedRecordId { get; private set; } = string.Empty;

        public object Handle(HttpRequest request)
        {
            Sent.Add(request);
            if (ThrowOn != null && request.GetType() == ThrowOnType)
                throw ThrowOn;
            switch (request)
            {
                case DescribeDomainsRequest:
                    var domains = new DescribeDomainsResponse { Domains = new List<DescribeDomainsResponse.DescribeDomains_Domain>() };
                    foreach (var n in DomainNames)
                        domains.Domains.Add(new DescribeDomainsResponse.DescribeDomains_Domain { DomainName = n });
                    domains.TotalCount = domains.Domains.Count;
                    return domains;
                case DescribeDomainRecordsRequest d:
                    return RecResponder(d);
                case AddDomainRecordRequest a:
                    AddedValue = a._Value;
                    return new AddDomainRecordResponse { RecordId = "row-42" };
                case DeleteDomainRecordRequest del:
                    DeletedRecordId = del.RecordId;
                    return new DeleteDomainRecordResponse { RecordId = del.RecordId };
                default:
                    throw new InvalidOperationException($"unexpected request {request.GetType().Name}");
            }
        }

        public List<HttpRequest> Of<T>() => Sent.Where(r => r is T).ToList();

        private static DescribeDomainRecordsResponse Rows(string rr, params (string Id, string Value)[] rows)
        {
            var resp = new DescribeDomainRecordsResponse
            {
                TotalCount = rows.Length,
                DomainRecords = new List<DescribeDomainRecordsResponse.DescribeDomainRecords_Record>(),
            };
            foreach (var (id, value) in rows)
                resp.DomainRecords.Add(new DescribeDomainRecordsResponse.DescribeDomainRecords_Record
                {
                    RecordId = id,
                    _Value = value,
                    RR = rr,
                    Type = "TXT",
                });
            return resp;
        }

        public static DescribeDomainRecordsResponse RowSet(string rr, params (string Id, string Value)[] rows) => Rows(rr, rows);
    }

    private static AliyunDnsProvider Svc(FakeAlidns fake) =>
        new(NullLogger<AliyunDnsProvider>.Instance, fake.Handle);

    private static DnsAuthConfig Cred() =>
        new() { ProviderType = "aliyun", AccessKeyId = "ak-test", AccessKeySecret = "sk-test", Name = "t", Region = "" };

    private static DnsCheckStep? Step(DnsCheckReport report, string code) =>
        report.Steps.FirstOrDefault(s => s.Code == code);

    // A1: RecordPrefix returns the label prefix inside the zone
    [Fact]
    public void A1_RecordPrefix_Subdomain_ReturnsPrefix()
    {
        Assert.Equal("_acme-challenge.www", DomainNames.RecordPrefix("_acme-challenge.www.example.com", "example.com"));
    }

    // A2: RecordPrefix for the apex itself returns @
    [Fact]
    public void A2_RecordPrefix_Apex_ReturnsAt()
    {
        Assert.Equal("@", DomainNames.RecordPrefix("example.com", "example.com"));
    }

    // A3: RecordPrefix throws when the record is not inside the zone
    [Fact]
    public void A3_RecordPrefix_ForeignRecord_Throws()
    {
        Assert.Throws<InvalidOperationException>(() => DomainNames.RecordPrefix("_acme-challenge.other.com", "example.com"));
    }

    // A4: SameValue tolerates quotes stored on the provider side
    [Fact]
    public void A4_SameValue_QuotedStored_Matches()
    {
        Assert.True(AliyunDnsProvider.SameValue("\"tok1\"", "tok1"));
        Assert.False(AliyunDnsProvider.SameValue("tok2", "tok1"));
    }

    // A5: the instantiated ProviderType is "aliyun"
    [Fact]
    public void A5_ProviderType_ReturnsAliyun()
    {
        var provider = new AliyunDnsProvider(NullLogger<AliyunDnsProvider>.Instance);
        Assert.Equal("aliyun", provider.ProviderType);
    }

    // A6: RAM denial maps to ERR.HTTP_FORBIDDEN with the grant hint
    [Fact]
    public void A6_DescribeError_ForbiddenMapsToHttpForbidden()
    {
        var (code, args) = AliyunDnsProvider.DescribeError(new ServerException("Forbidden.RAM", "no permission", "req-1"), null, "alidns:AddDomainRecord");
        Assert.Equal(DnsCheckCodes.ErrHttpForbidden, code);
        Assert.Equal("alidns:AddDomainRecord", args["action"]);
        Assert.Equal("Forbidden.RAM", args["provider_error_code"]);
    }

    // A7: signature failure maps to credential errors, ak/sk distinguished by cause
    [Fact]
    public void A7_DescribeError_SignatureAndKeyErrorsMapToCredential()
    {
        var (c1, a1) = AliyunDnsProvider.DescribeError(new ServerException("SignatureDoesNotMatch", "bad sk", "req-2"), null, null);
        Assert.Equal(DnsCheckCodes.ErrCredential, c1);
        Assert.Equal("sk", a1["cause"]);
        var (c2, a2) = AliyunDnsProvider.DescribeError(new ServerException("InvalidAccessKeyId.NotFound", "no such ak", "req-3"), null, null);
        Assert.Equal(DnsCheckCodes.ErrCredential, c2);
        Assert.Equal("ak", a2["cause"]);
    }

    // A8: client-side network failures map to ERR.NETWORK with the endpoint hint
    [Fact]
    public void A8_DescribeError_NetworkMapsToEndpoints()
    {
        var (code, args) = AliyunDnsProvider.DescribeError(new ClientException("SDK.ServerUnreachable", "connection refused"), null, null);
        Assert.Equal(DnsCheckCodes.ErrNetwork, code);
        Assert.Equal("alidns.aliyuncs.com", args["endpoints"]);
    }

    // A9: business ServerExceptions without special meaning map to ERR.HTTP
    [Fact]
    public void A9_DescribeError_GenericServerExceptionMapsToHttp()
    {
        var (code, args) = AliyunDnsProvider.DescribeError(new ServerException("InvalidDomainName", "not a domain", "req-4"), null, null);
        Assert.Equal(DnsCheckCodes.ErrHttp, code);
        Assert.Equal("InvalidDomainName", args["provider_error_code"]);
    }

    // A10: zone-not-found state maps to ERR.STATE (InvalidOperationException)
    [Fact]
    public void A10_DescribeError_StateMapsToState()
    {
        var (code, args) = AliyunDnsProvider.DescribeError(new InvalidOperationException("no zone"), null, null);
        Assert.Equal(DnsCheckCodes.ErrState, code);
        Assert.Equal("no zone", args["error_detail"]);
    }

    // A11: AddTxtAsync inserts a row with zone + RR prefix + single value, TTL 600, default line
    [Fact]
    public async Task A11_AddTxt_AbsentValue_InsertsSingleRow()
    {
        var fake = new FakeAlidns { RecResponder = r => FakeAlidns.RowSet(r.KeyWord!, ("row-1", "old")) };
        await Svc(fake).AddTxtAsync("www.example.com", "_acme-challenge.www.example.com", "tok", Cred());
        var adds = fake.Of<AddDomainRecordRequest>().Cast<AddDomainRecordRequest>().ToList();
        var add = Assert.Single(adds);
        Assert.Equal("example.com", add.DomainName);
        Assert.Equal("_acme-challenge.www", add.RR);
        Assert.Equal("TXT", add.Type);
        Assert.Equal("tok", add._Value);
        Assert.Equal((long?)600, add.TTL);
        Assert.Equal("default", add.Line);
    }

    // A12: AddTxtAsync is a no-op when a row already carries the value
    [Fact]
    public async Task A12_AddTxt_ValuePresent_NoWrite()
    {
        var fake = new FakeAlidns { RecResponder = r => FakeAlidns.RowSet(r.KeyWord!, ("row-1", "tok")) };
        await Svc(fake).AddTxtAsync("www.example.com", "_acme-challenge.www.example.com", "tok", Cred());
        Assert.Empty(fake.Of<AddDomainRecordRequest>());
    }

    // A13: RemoveTxtAsync deletes exactly the rows carrying the value
    [Fact]
    public async Task A13_RemoveTxt_DeletesOnlyMatchingRows()
    {
        var fake = new FakeAlidns { RecResponder = r => FakeAlidns.RowSet(r.KeyWord!, ("row-1", "tok"), ("row-2", "other"), ("row-3", "tok")) };
        await Svc(fake).RemoveTxtAsync("www.example.com", "_acme-challenge.www.example.com", "tok", Cred());
        var dels = fake.Of<DeleteDomainRecordRequest>().Cast<DeleteDomainRecordRequest>().ToList();
        Assert.Equal(new[] { "row-1", "row-3" }, dels.Select(d => d.RecordId));
    }

    // A14: ListTxtRows pages past the first page while more rows remain
    [Fact]
    public async Task A14_ListTxtRows_Paginates()
    {
        var fake = new FakeAlidns
        {
            RecResponder = r =>
            {
                var resp = new DescribeDomainRecordsResponse
                {
                    TotalCount = 600,
                    PageNumber = r.PageNumber,
                    PageSize = r.PageSize,
                    DomainRecords = new List<DescribeDomainRecordsResponse.DescribeDomainRecords_Record>(),
                };
                var n = r.PageNumber == 1 ? 500 : 100;
                for (var i = 0; i < n; i++)
                    resp.DomainRecords.Add(new DescribeDomainRecordsResponse.DescribeDomainRecords_Record { RecordId = $"{r.PageNumber}-{i}", _Value = "x", RR = "_acme-challenge.www" });
                return resp;
            },
        };
        await Svc(fake).RemoveTxtAsync("www.example.com", "_acme-challenge.www.example.com", "x", Cred());
        var lists = fake.Of<DescribeDomainRecordsRequest>().Cast<DescribeDomainRecordsRequest>().ToList();
        Assert.Equal(2, lists.Count);
        Assert.Equal(new long?[] { 1, 2 }, lists.Select(r => r.PageNumber));
        Assert.All(lists, r =>
        {
            Assert.Equal("_acme-challenge.www", r.KeyWord);
            Assert.Equal("EXACT", r.SearchMode);
            Assert.Equal("TXT", r.Type);
        });
    }

    // A15: CheckCredentialAsync passes when the identity call succeeds
    [Fact]
    public async Task A15_CheckCredential_Ok_Passes()
    {
        var report = await Svc(new FakeAlidns()).CheckCredentialAsync(Cred());
        Assert.Equal(DnsCheckStatus.Passed, Step(report, DnsCheckCodes.StepAkAuth)!.Status);
    }

    // A16: CheckCredentialAsync treats RAM denial as a valid identity and names the missing grant
    [Fact]
    public async Task A16_CheckCredential_Forbidden_PassesWithMissingAction()
    {
        var fake = new FakeAlidns { ThrowOn = new ServerException("Forbidden.RAM", "no permission", "req-5"), ThrowOnType = typeof(DescribeDomainsRequest) };
        var step = Step(await Svc(fake).CheckCredentialAsync(Cred()), DnsCheckCodes.StepAkAuth);
        Assert.Equal(DnsCheckStatus.Passed, step!.Status);
        Assert.Equal("alidns:DescribeDomains", step.Args!["missing_action"]);
    }

    // A17: CheckCredentialAsync fails on a bad key
    [Fact]
    public async Task A17_CheckCredential_BadKey_Fails()
    {
        var fake = new FakeAlidns { ThrowOn = new ServerException("InvalidAccessKeyId.NotFound", "no ak", "req-6"), ThrowOnType = typeof(DescribeDomainsRequest) };
        var step = Step(await Svc(fake).CheckCredentialAsync(Cred()), DnsCheckCodes.StepAkAuth);
        Assert.Equal(DnsCheckStatus.Failed, step!.Status);
        Assert.Equal(DnsCheckCodes.ErrCredential, step.Args!["error_code"]);
    }

    // A18: CheckDomainAsync happy path: all five steps pass
    [Fact]
    public async Task A18_CheckDomain_HappyPath_AllPassed()
    {
        var fake = new FakeAlidns();
        // the find step must see the value the add step wrote
        fake.RecResponder = r => FakeAlidns.RowSet(r.KeyWord!, ("row-42", fake.AddedValue));
        var report = await Svc(fake).CheckDomainAsync("www.example.com", Cred());
        Assert.Equal(DnsCheckStatus.Passed, Step(report, DnsCheckCodes.StepZoneFind)!.Status);
        Assert.Equal("example.com", Step(report, DnsCheckCodes.StepZoneFind)!.Args!["zone_name"]);
        Assert.Equal(DnsCheckStatus.Passed, Step(report, DnsCheckCodes.StepRecordList)!.Status);
        Assert.Equal(DnsCheckStatus.Passed, Step(report, DnsCheckCodes.StepTxtAdd)!.Status);
        Assert.Equal(DnsCheckStatus.Passed, Step(report, DnsCheckCodes.StepTxtFind)!.Status);
        Assert.Equal(DnsCheckStatus.Passed, Step(report, DnsCheckCodes.StepTxtDelete)!.Status);
        Assert.Equal("row-42", fake.DeletedRecordId);
    }

    // A19: CheckDomainAsync reports the zone miss with the tried candidates and skips the rest
    [Fact]
    public async Task A19_CheckDomain_ZoneMissing_FailsZoneSkipsRest()
    {
        var fake = new FakeAlidns { DomainNames = new List<string>() };
        var report = await Svc(fake).CheckDomainAsync("www.example.com", Cred());
        var zone = Step(report, DnsCheckCodes.StepZoneFind)!;
        Assert.Equal(DnsCheckStatus.Failed, zone.Status);
        Assert.Contains("example.com", zone.Args!["tried"]);
        Assert.Equal(DnsCheckStatus.Skipped, Step(report, DnsCheckCodes.StepTxtAdd)!.Status);
        Assert.Equal(DnsCheckStatus.Skipped, Step(report, DnsCheckCodes.StepTxtDelete)!.Status);
    }

    // A20: CheckDomainAsync skips find/delete when the test row cannot be written
    [Fact]
    public async Task A20_CheckDomain_AddFails_SkipsFindAndDelete()
    {
        var fake = new FakeAlidns { ThrowOn = new ServerException("Forbidden.RAM", "no add", "req-7"), ThrowOnType = typeof(AddDomainRecordRequest) };
        var report = await Svc(fake).CheckDomainAsync("www.example.com", Cred());
        var add = Step(report, DnsCheckCodes.StepTxtAdd)!;
        Assert.Equal(DnsCheckStatus.Failed, add.Status);
        Assert.Equal("alidns:AddDomainRecord", add.Args!["action"]);
        Assert.Equal(DnsCheckStatus.Skipped, Step(report, DnsCheckCodes.StepTxtFind)!.Status);
        Assert.Equal(DnsCheckStatus.Skipped, Step(report, DnsCheckCodes.StepTxtDelete)!.Status);
    }

    // A21: CheckDomainAsync flags a leftover test row when delete is denied
    [Fact]
    public async Task A21_CheckDomain_DeleteFails_FailsDeleteStep()
    {
        var fake = new FakeAlidns
        {
            ThrowOn = new ServerException("Forbidden.RAM", "no delete", "req-8"),
            ThrowOnType = typeof(DeleteDomainRecordRequest),
        };
        fake.RecResponder = r => FakeAlidns.RowSet(r.KeyWord!, ("row-42", fake.AddedValue));
        var report = await Svc(fake).CheckDomainAsync("www.example.com", Cred());
        var del = Step(report, DnsCheckCodes.StepTxtDelete)!;
        Assert.Equal(DnsCheckStatus.Failed, del.Status);
        Assert.Equal(DnsCheckCodes.ErrHttpForbidden, del.Args!["error_code"]);
        Assert.StartsWith("_certowl-check-", del.Args["record"]);
    }

    // A22: the zone lookup walks candidates longest-first, so a hosted subdomain zone wins
    [Fact]
    public async Task A22_CheckDomain_SubdomainZone_WinsOverParent()
    {
        var fake = new FakeAlidns { DomainNames = new List<string> { "shop.example.com" } };
        var report = await Svc(fake).CheckDomainAsync("www.shop.example.com", Cred());
        Assert.Equal("shop.example.com", Step(report, DnsCheckCodes.StepZoneFind)!.Args!["zone_name"]);
    }

    // A23: DI registers both providers; the caller resolves by ProviderType
    [Fact]
    public void A23_DI_RegistersProvidersResolvableByType()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<IDnsProvider, HuaweiCloudDnsProvider>();
        services.AddScoped<IDnsProvider, AliyunDnsProvider>();
        var sp = services.BuildServiceProvider();
        var list = sp.GetServices<IDnsProvider>().ToList();
        Assert.Equal(2, list.Count);
        Assert.Contains(list, p => p.ProviderType == "huaweicloud");
        Assert.Contains(list, p => p.ProviderType == "aliyun");
    }
    // A24: the find step re-queries when a just-written row is not visible yet (read lag)
    [Fact]
    public async Task A24_CheckDomain_FindLagsFirstLook_RetriesAndPasses()
    {
        var fake = new FakeAlidns();
        var lookups = 0;
        fake.RecResponder = r =>
            r.KeyWord == null
                ? new DescribeDomainRecordsResponse { TotalCount = 3 }
                : ++lookups == 1
                    ? FakeAlidns.RowSet(r.KeyWord!)
                    : FakeAlidns.RowSet(r.KeyWord!, ("row-42", fake.AddedValue));
        var pauses = 0;
        var svc = Svc(fake);
        svc.FindPause = _ => pauses++;
        var report = await svc.CheckDomainAsync("www.example.com", Cred());
        Assert.Equal(DnsCheckStatus.Passed, Step(report, DnsCheckCodes.StepTxtFind)!.Status);
        Assert.Equal(1, pauses);
    }

    // A25: the find step fails only after exhausting the retries
    [Fact]
    public async Task A25_CheckDomain_FindNeverVisible_FailsAfterRetries()
    {
        var fake = new FakeAlidns
        {
            RecResponder = r => r.KeyWord == null
            ? new DescribeDomainRecordsResponse { TotalCount = 3 }
            : FakeAlidns.RowSet(r.KeyWord!)
        };
        var pauses = 0;
        var svc = Svc(fake);
        svc.FindPause = _ => pauses++;
        var report = await svc.CheckDomainAsync("www.example.com", Cred());
        Assert.Equal(DnsCheckStatus.Failed, Step(report, DnsCheckCodes.StepTxtFind)!.Status);
        Assert.Equal(2, pauses);
    }
}
