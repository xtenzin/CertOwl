using Aliyun.Acs.Alidns.Model.V20150109;
using Aliyun.Acs.Core.Http;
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

public class DnsRecordOperatorTests
{
    // Recording fake for the Alibaba Cloud SDK seam: captures every request, replays scripted
    // responses. Mirrors the fake in AliyunDnsProviderTests, extended for the update request.
    private sealed class FakeAlidns
    {
        public List<HttpRequest> Sent { get; } = new();
        public List<string> DomainNames { get; set; } = new() { "example.com" };
        public Func<DescribeDomainRecordsRequest, DescribeDomainRecordsResponse> RecResponder { get; set; }
            = _ => new DescribeDomainRecordsResponse { TotalCount = 0 };
        public List<AddDomainRecordRequest> Added { get; } = new();
        public List<UpdateDomainRecordRequest> Updated { get; } = new();
        public List<DeleteDomainRecordRequest> Deleted { get; } = new();

        public object Handle(HttpRequest request)
        {
            Sent.Add(request);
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
                    Added.Add(a);
                    return new AddDomainRecordResponse { RecordId = "row-" + Added.Count };
                case UpdateDomainRecordRequest u:
                    Updated.Add(u);
                    return new UpdateDomainRecordResponse { RecordId = u.RecordId };
                case DeleteDomainRecordRequest del:
                    Deleted.Add(del);
                    return new DeleteDomainRecordResponse { RecordId = del.RecordId };
                default:
                    throw new InvalidOperationException($"unexpected request {request.GetType().Name}");
            }
        }

        public List<T> Of<T>() => Sent.OfType<T>().ToList();

        public static DescribeDomainRecordsResponse Rows(long total, params DescribeDomainRecordsResponse.DescribeDomainRecords_Record[] rows) =>
            new() { TotalCount = total, DomainRecords = rows.ToList() };

        public static DescribeDomainRecordsResponse.DescribeDomainRecords_Record Row(string id, string rr, string type, string value) =>
            new() { RecordId = id, RR = rr, Type = type, _Value = value };
    }

    private static AliyunDnsProvider Aliyun(FakeAlidns fake) =>
        new(NullLogger<AliyunDnsProvider>.Instance, fake.Handle);

    // Recording fake for the Tencent Cloud SDK seam: captures every request, replays scripted
    // responses, can raise the no-records business error. Mirrors FakeDnspod in
    // TencentCloudDnsProviderTests, extended for the modify request.
    private sealed class FakeDnspod
    {
        public List<object> Sent { get; } = new();
        public List<string> DomainNames { get; set; } = new() { "example.com" };
        public Func<DescribeRecordListRequest, RecordListItem[]> Responder { get; set; } = _ => Array.Empty<RecordListItem>();
        public Exception? ThrowOnList { get; set; }
        public List<CreateRecordRequest> Created { get; } = new();
        public List<ModifyRecordRequest> Modified { get; } = new();
        public List<DeleteRecordRequest> Deleted { get; } = new();

        public Task<object> Handle(object request)
        {
            Sent.Add(request);
            switch (request)
            {
                case DescribeDomainListRequest:
                    var domains = new DescribeDomainListResponse
                    {
                        DomainList = DomainNames.Select(n => new DomainListItem { Name = n, DomainId = 1 }).ToArray(),
                        DomainCountInfo = new DomainCountInfo { AllTotal = (ulong)DomainNames.Count },
                    };
                    return Task.FromResult<object>(domains);
                case DescribeRecordListRequest r:
                    if (ThrowOnList != null)
                        throw ThrowOnList;
                    return Task.FromResult<object>(new DescribeRecordListResponse { RecordList = Responder(r) });
                case CreateRecordRequest c:
                    Created.Add(c);
                    return Task.FromResult<object>(new CreateRecordResponse { RecordId = (ulong)Created.Count });
                case ModifyRecordRequest m:
                    Modified.Add(m);
                    return Task.FromResult<object>(new ModifyRecordResponse());
                case DeleteRecordRequest del:
                    Deleted.Add(del);
                    return Task.FromResult<object>(new DeleteRecordResponse());
                default:
                    throw new InvalidOperationException($"unexpected request {request.GetType().Name}");
            }
        }

        public List<T> Of<T>() => Sent.OfType<T>().ToList();

        public static RecordListItem Item(ulong id, string name, string type, string value) =>
            new() { RecordId = id, Name = name, Type = type, Value = value };
    }

    private static TencentCloudDnsProvider Tencent(FakeDnspod fake) =>
        new(NullLogger<TencentCloudDnsProvider>.Instance, fake.Handle);

    private static DnsAuthConfig AliyunCred() =>
        new() { ProviderType = "aliyun", AccessKeyId = "ak-test", AccessKeySecret = "sk-test", Name = "t", Region = "" };

    private static DnsAuthConfig TencentCred() =>
        new() { ProviderType = "tencentcloud", AccessKeyId = "sid-test", AccessKeySecret = "skey-test", Name = "t", Region = "" };

    // R1: the Alibaba Cloud listing drops the type filter, keeps every type under the name and
    // maps each row to a single-value record row (rule 32 needs to see conflicting types)
    [Fact]
    public async Task Aliyun_ListRecords_ListsEveryType_UnderName()
    {
        var fake = new FakeAlidns();
        fake.RecResponder = _ => FakeAlidns.Rows(3,
            FakeAlidns.Row("1", "ddns", "A", "1.2.3.4"),
            FakeAlidns.Row("2", "ddns", "CNAME", "cdn.example.net"),
            FakeAlidns.Row("3", "www", "A", "5.6.7.8")); // other name: filtered out client-side
        var rows = await Aliyun(fake).ListRecordsAsync("ddns.example.com", "ddns.example.com", AliyunCred());
        Assert.Equal(new[] { "1", "2" }, rows.Select(r => r.Id));
        Assert.Equal(new[] { "A", "CNAME" }, rows.Select(r => r.Type));
        Assert.All(rows, r => Assert.Equal("ddns.example.com", r.Name));
        Assert.All(rows, r => Assert.Single(r.Values));
        var req = Assert.Single(fake.Of<DescribeDomainRecordsRequest>());
        Assert.Null(req.Type); // no type filter: every type must come back
        Assert.Equal("ddns", req.KeyWord);
        Assert.Equal("EXACT", req.SearchMode);
    }

    // R2: the Alibaba Cloud listing paginates until TotalCount is covered
    [Fact]
    public async Task Aliyun_ListRecords_Paginates()
    {
        var fake = new FakeAlidns();
        var page1 = Enumerable.Range(0, 500).Select(i => FakeAlidns.Row("a" + i, "ddns", "A", "10.0.0." + (i % 250))).ToArray();
        var page2 = new[] { FakeAlidns.Row("b1", "ddns", "AAAA", "2001:db8::1") };
        fake.RecResponder = req => req.PageNumber == 1
            ? FakeAlidns.Rows(501, page1)
            : FakeAlidns.Rows(501, page2);
        var rows = await Aliyun(fake).ListRecordsAsync("ddns.example.com", "ddns.example.com", AliyunCred());
        Assert.Equal(501, rows.Count);
        var listReqs = fake.Of<DescribeDomainRecordsRequest>();
        Assert.Equal(new long?[] { 1, 2 }, listReqs.Select(r => r.PageNumber));
    }

    // R3: the Alibaba Cloud create writes one row per value with the DDNS TTL and default line
    [Fact]
    public async Task Aliyun_Create_MultipleValues_OneRowPerValue()
    {
        var fake = new FakeAlidns();
        await Aliyun(fake).CreateRecordAsync("ddns.example.com", "ddns.example.com", "A", new[] { "1.2.3.4", "5.6.7.8" }, AliyunCred());
        Assert.Equal(2, fake.Added.Count);
        Assert.All(fake.Added, a =>
        {
            Assert.Equal("example.com", a.DomainName);
            Assert.Equal("ddns", a.RR);
            Assert.Equal("A", a.Type);
            Assert.Equal(600L, a.TTL);
            Assert.Equal("default", a.Line);
        });
        Assert.Equal(new[] { "1.2.3.4", "5.6.7.8" }, fake.Added.Select(a => a._Value));
    }

    // R4: the Alibaba Cloud update rewrites the addressed row and keeps the line
    [Fact]
    public async Task Aliyun_Update_SingleValue_RewritesRow()
    {
        var fake = new FakeAlidns();
        await Aliyun(fake).UpdateRecordAsync("ddns.example.com", "ddns.example.com", "A", "row-9", new[] { "9.9.9.9" }, AliyunCred());
        var u = Assert.Single(fake.Updated);
        Assert.Equal("row-9", u.RecordId);
        Assert.Equal("ddns", u.RR);
        Assert.Equal("A", u.Type);
        Assert.Equal("9.9.9.9", u._Value);
        Assert.Equal(600L, u.TTL);
        Assert.Equal("default", u.Line);
    }

    // R5: the Alibaba Cloud update rejects more than one value (rows carry one value each)
    [Fact]
    public async Task Aliyun_Update_MultipleValues_Throws()
    {
        var fake = new FakeAlidns();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Aliyun(fake).UpdateRecordAsync("ddns.example.com", "ddns.example.com", "A", "row-9", new[] { "1.1.1.1", "2.2.2.2" }, AliyunCred()));
        Assert.Empty(fake.Updated);
    }

    // R6: the Alibaba Cloud delete addresses the row by id only
    [Fact]
    public async Task Aliyun_Delete_UsesRecordId()
    {
        var fake = new FakeAlidns();
        await Aliyun(fake).DeleteRecordAsync("ddns.example.com", "ddns.example.com", "row-9", AliyunCred());
        var d = Assert.Single(fake.Deleted);
        Assert.Equal("row-9", d.RecordId);
    }

    // R7: the apex record is addressed with the @ prefix
    [Fact]
    public async Task Aliyun_ListRecords_Apex_UsesAtPrefix()
    {
        var fake = new FakeAlidns();
        await Aliyun(fake).ListRecordsAsync("example.com", "example.com", AliyunCred());
        var req = Assert.Single(fake.Of<DescribeDomainRecordsRequest>());
        Assert.Equal("@", req.KeyWord);
    }

    // R8: the Tencent Cloud listing drops the type filter and carries row ids as text
    [Fact]
    public async Task Tencent_ListRecords_ListsEveryType_UnderName()
    {
        var fake = new FakeDnspod();
        fake.Responder = _ => new[]
        {
            FakeDnspod.Item(11, "ddns", "A", "1.2.3.4"),
            FakeDnspod.Item(12, "ddns", "CNAME", "cdn.example.net"),
            FakeDnspod.Item(13, "www", "A", "5.6.7.8"), // other name: filtered out client-side
        };
        var rows = await Tencent(fake).ListRecordsAsync("ddns.example.com", "ddns.example.com", TencentCred());
        Assert.Equal(new[] { "11", "12" }, rows.Select(r => r.Id));
        Assert.Equal(new[] { "A", "CNAME" }, rows.Select(r => r.Type));
        Assert.All(rows, r => Assert.Single(r.Values));
        var req = Assert.Single(fake.Of<DescribeRecordListRequest>());
        Assert.Null(req.RecordType); // no type filter: every type must come back
        Assert.Equal("ddns", req.Subdomain);
    }

    // R9: the Tencent Cloud no-records business error reads as an empty listing
    [Fact]
    public async Task Tencent_ListRecords_NoDataError_ReturnsEmpty()
    {
        var fake = new FakeDnspod();
        fake.ThrowOnList = new TencentCloudSDKException("no record", "ResourceNotFound.NoDataOfRecord", "req-1");
        var rows = await Tencent(fake).ListRecordsAsync("ddns.example.com", "ddns.example.com", TencentCred());
        Assert.Empty(rows);
    }

    // R10: the Tencent Cloud create writes one row per value with the default line
    [Fact]
    public async Task Tencent_Create_MultipleValues_OneRowPerValue()
    {
        var fake = new FakeDnspod();
        await Tencent(fake).CreateRecordAsync("ddns.example.com", "ddns.example.com", "AAAA", new[] { "2001:db8::1", "2001:db8::2" }, TencentCred());
        Assert.Equal(2, fake.Created.Count);
        Assert.All(fake.Created, c =>
        {
            Assert.Equal("example.com", c.Domain);
            Assert.Equal("ddns", c.SubDomain);
            Assert.Equal("AAAA", c.RecordType);
            Assert.Equal(600UL, c.TTL);
            Assert.Equal("默认", c.RecordLine);
        });
        Assert.Equal(new[] { "2001:db8::1", "2001:db8::2" }, fake.Created.Select(c => c.Value));
    }

    // R11: the Tencent Cloud update rewrites the addressed row
    [Fact]
    public async Task Tencent_Update_SingleValue_RewritesRow()
    {
        var fake = new FakeDnspod();
        await Tencent(fake).UpdateRecordAsync("ddns.example.com", "ddns.example.com", "A", "42", new[] { "9.9.9.9" }, TencentCred());
        var m = Assert.Single(fake.Modified);
        Assert.Equal(42UL, m.RecordId);
        Assert.Equal("example.com", m.Domain);
        Assert.Equal("ddns", m.SubDomain);
        Assert.Equal("A", m.RecordType);
        Assert.Equal("9.9.9.9", m.Value);
        Assert.Equal(600UL, m.TTL);
        Assert.Equal("默认", m.RecordLine);
    }

    // R11b: the Tencent Cloud create carries the clipped record description as Remark (rule 33)
    [Fact]
    public async Task Tencent_Create_CarriesClippedRemark()
    {
        var fake = new FakeDnspod();
        await Tencent(fake).CreateRecordAsync("ddns.example.com", "ddns.example.com", "A", new[] { "1.1.1.1" }, TencentCred(), new string('D', 300));
        var c = Assert.Single(fake.Created);
        Assert.Equal(new string('D', 48), c.Remark);
    }

    // R11c: without a description the create leaves Remark unset (rule 33)
    [Fact]
    public async Task Tencent_Create_WithoutDescription_LeavesRemarkUnset()
    {
        var fake = new FakeDnspod();
        await Tencent(fake).CreateRecordAsync("ddns.example.com", "ddns.example.com", "A", new[] { "1.1.1.1" }, TencentCred());
        var c = Assert.Single(fake.Created);
        Assert.Null(c.Remark);
    }

    // R11d: the Tencent Cloud update sets the Remark, or clears it when the description is empty (rule 33)
    [Fact]
    public async Task Tencent_Update_SetsOrClearsRemark()
    {
        var fake = new FakeDnspod();
        await Tencent(fake).UpdateRecordAsync("ddns.example.com", "ddns.example.com", "A", "42", new[] { "9.9.9.9" }, TencentCred(), "home edge");
        await Tencent(fake).UpdateRecordAsync("ddns.example.com", "ddns.example.com", "A", "42", new[] { "9.9.9.9" }, TencentCred(), "");
        Assert.Equal("home edge", fake.Modified[0].Remark);
        Assert.Equal(string.Empty, fake.Modified[1].Remark);
    }

    // R12: the Tencent Cloud update rejects a foreign row id and more than one value
    [Fact]
    public async Task Tencent_Update_InvalidInputs_Throw()
    {
        var fake = new FakeDnspod();
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Tencent(fake).UpdateRecordAsync("ddns.example.com", "ddns.example.com", "A", "not-a-number", new[] { "9.9.9.9" }, TencentCred()));
        await Assert.ThrowsAsync<ArgumentException>(() =>
            Tencent(fake).UpdateRecordAsync("ddns.example.com", "ddns.example.com", "A", "42", new[] { "1.1.1.1", "2.2.2.2" }, TencentCred()));
        Assert.Empty(fake.Modified);
    }

    // R13: the Tencent Cloud delete parses the text id and addresses zone plus row
    [Fact]
    public async Task Tencent_Delete_ParsesIdAndSends()
    {
        var fake = new FakeDnspod();
        await Tencent(fake).DeleteRecordAsync("ddns.example.com", "ddns.example.com", "7", TencentCred());
        var d = Assert.Single(fake.Deleted);
        Assert.Equal("example.com", d.Domain);
        Assert.Equal(7UL, d.RecordId);
    }

    // R14: every provider exposes the record operator under its own provider type; DI registers
    // all three and the caller resolves by ProviderType (mirrors the IDnsProvider DI test)
    [Fact]
    public void AllProviders_ImplementRecordOperator_DiResolvableByType()
    {
        IDnsRecordOperator hw = new HuaweiCloudDnsProvider(NullLogger<HuaweiCloudDnsProvider>.Instance);
        IDnsRecordOperator ali = new AliyunDnsProvider(NullLogger<AliyunDnsProvider>.Instance);
        IDnsRecordOperator tc = new TencentCloudDnsProvider(NullLogger<TencentCloudDnsProvider>.Instance);
        Assert.Equal("huaweicloud", hw.ProviderType);
        Assert.Equal("aliyun", ali.ProviderType);
        Assert.Equal("tencentcloud", tc.ProviderType);

        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<IDnsRecordOperator, HuaweiCloudDnsProvider>();
        services.AddScoped<IDnsRecordOperator, AliyunDnsProvider>();
        services.AddScoped<IDnsRecordOperator, TencentCloudDnsProvider>();
        var sp = services.BuildServiceProvider();
        var list = sp.GetServices<IDnsRecordOperator>().ToList();
        Assert.Equal(3, list.Count);
        Assert.Contains(list, p => p.ProviderType == "huaweicloud");
        Assert.Contains(list, p => p.ProviderType == "aliyun");
        Assert.Contains(list, p => p.ProviderType == "tencentcloud");
    }
}
