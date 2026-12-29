using AlibabaCloud.SDK.Cdn20180510.Models;
using CertOwl.CloudPlatforms.Aliyun;
using CertOwl.CloudPlatforms.HuaweiCloud;
using CertOwl.CloudPlatforms.TencentCloud;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using CertOwl.Services;
using Microsoft.Extensions.DependencyInjection;
using Tea;
using TencentCloud.Cdn.V20180606.Models;
using TencentCloud.Common;

namespace CertOwl.Tests;

public class MultiCloudCdnClientTests
{
    private static DnsAuthConfig Cred() =>
        new() { ProviderType = "aliyun", AccessKeyId = "ak-test", AccessKeySecret = "sk-test", Name = "t", Region = "" };

    private static CdnBinding Binding() => new("certowl-example.com", "9001", "FULL", "KEY");

    // ---------- Alibaba Cloud CDN ----------

    private sealed class FakeAliCdn
    {
        public List<object> Sent { get; } = new();
        public Func<DescribeUserDomainsRequest, DescribeUserDomainsResponse> ListResponder { get; set; }
            = _ => Page(300, 1);
        public Exception? ThrowOn { get; set; }
        public Type? ThrowOnType { get; set; }
        public List<(string Host, string Protocol, string CertType, long? CertId, string? CertRegion)> Sets { get; } = new();

        public Task<object> Handle(object request)
        {
            Sent.Add(request);
            if (ThrowOn != null && request.GetType() == ThrowOnType)
                throw ThrowOn;
            switch (request)
            {
                case DescribeUserDomainsRequest d:
                    return Task.FromResult<object>(ListResponder(d));
                case SetCdnDomainSSLCertificateRequest s:
                    Sets.Add((s.DomainName!, s.SSLProtocol!, s.CertType!, s.CertId, s.CertRegion));
                    return Task.FromResult<object>(new SetCdnDomainSSLCertificateResponse
                    {
                        Body = new SetCdnDomainSSLCertificateResponseBody(),
                    });
                default:
                    throw new InvalidOperationException($"unexpected request {request.GetType().Name}");
            }
        }

        public List<object> Of<T>() => Sent.Where(r => r is T).ToList();

        // a full page for every requested page until the last one
        public static DescribeUserDomainsResponse Page(long total, long currentPage)
        {
            var body = new DescribeUserDomainsResponseBody
            {
                TotalCount = total,
                PageNumber = currentPage,
                PageSize = 200,
                Domains = new DescribeUserDomainsResponseBody.DescribeUserDomainsResponseBodyDomains
                {
                    PageData = new List<DescribeUserDomainsResponseBody.DescribeUserDomainsResponseBodyDomains.DescribeUserDomainsResponseBodyDomainsPageData>(),
                },
            };
            var remaining = total - (currentPage - 1) * 200;
            var n = (int)Math.Min(200, remaining);
            for (var i = 0; i < n; i++)
                body.Domains.PageData.Add(new DescribeUserDomainsResponseBody.DescribeUserDomainsResponseBodyDomains.DescribeUserDomainsResponseBodyDomainsPageData
                {
                    DomainName = $"cdn{i + (currentPage - 1) * 200}.example.com",
                    DomainStatus = i % 2 == 0 ? "online" : "offline",
                    SslProtocol = i % 3 == 0 ? "on" : "off",
                });
            return new DescribeUserDomainsResponse { Body = body };
        }
    }

    private static AliyunCdnClient AliSvc(FakeAliCdn fake) => new(fake.Handle);

    // AC1: provider shape: aliyun, hosting-first, cdn: grant names
    [Fact]
    public void AC1_AliCdn_ProviderShape()
    {
        var cdn = new AliyunCdnClient();
        Assert.Equal("aliyun", cdn.ProviderType);
        Assert.True(cdn.RequiresHostingCertificate);
        Assert.Equal("cdn:DescribeUserDomains", cdn.ActionForStep(SyncCodes.StepCdnMatch));
        Assert.Equal("cdn:SetCdnDomainSSLCertificate", cdn.ActionForStep(SyncCodes.StepCdnHttps));
    }

    // AC2: QueryDomainsAsync pages all domains and maps SslProtocol to 1/0
    [Fact]
    public async Task AC2_AliCdn_Query_PagesAndMapsSwitch()
    {
        var fake = new FakeAliCdn { ListResponder = r => FakeAliCdn.Page(450, r.PageNumber ?? 1) };
        var list = await AliSvc(fake).QueryDomainsAsync(Cred());
        Assert.Equal(450, list.Count);
        Assert.Equal(3, fake.Of<DescribeUserDomainsRequest>().Count);
        Assert.Equal("online", list[0].Status);
        Assert.Equal(1, list[0].HttpsSwitch); // page index 0: i%3==0
        Assert.Equal(0, list[1].HttpsSwitch);
    }

    // AC3: binding sends the cas track: SSLProtocol=on, CertType=cas, numeric CertId, CertRegion
    [Fact]
    public async Task AC3_AliCdn_Update_UsesCasTrack()
    {
        var fake = new FakeAliCdn();
        var results = await AliSvc(fake).UpdateHttpsCertificateAsync(Cred(), new[] { "a.example.com", "b.example.com" }, Binding());
        Assert.All(results, r => Assert.Equal("success", r.Status));
        Assert.Equal(2, fake.Sets.Count);
        var first = fake.Sets[0];
        Assert.Equal("a.example.com", first.Host);
        Assert.Equal("on", first.Protocol);
        Assert.Equal("cas", first.CertType);
        Assert.Equal(9001, first.CertId);
        Assert.Equal("cn-hangzhou", first.CertRegion);
    }

    // AC4: Tea mapping via the CDN client: forbidden carries the cdn grant, network names the CDN endpoint
    [Fact]
    public void AC4_AliCdn_DescribeError()
    {
        var cdn = new AliyunCdnClient();
        var forbidden = new TeaException(new Dictionary<string, object> { ["code"] = "Forbidden.NearDailyLimit", ["message"] = "denied", ["statusCode"] = 403 });
        var (c1, a1) = cdn.DescribeError(forbidden, SyncCodes.StepCdnHttps);
        Assert.Equal(DnsCheckCodes.ErrHttpForbidden, c1);
        Assert.Equal("cdn:SetCdnDomainSSLCertificate", a1["action"]);
        var net = new TeaUnretryableException(null!, new System.Net.Http.HttpRequestException("refused"));
        var (c2, a2) = cdn.DescribeError(net, SyncCodes.StepCdnMatch);
        Assert.Equal(DnsCheckCodes.ErrNetwork, c2);
        Assert.Equal("cdn.aliyuncs.com", a2["endpoints"]);
    }

    // ---------- Tencent Cloud CDN ----------

    private sealed class FakeTxCdn
    {
        public List<object> Sent { get; } = new();
        public Exception? ThrowOn { get; set; }
        public Type? ThrowOnType { get; set; }
        public int ThrowTimes { get; set; } = 1;
        private int _thrown;
        public List<BriefDomain> Brief { get; set; } = new();
        public List<DetailDomain> Details { get; set; } = new();
        public UpdateDomainConfigRequest? LastUpdate { get; private set; }
        public DomainFilter[]? LastConfigFilters { get; private set; }

        public Task<object> Handle(object request)
        {
            Sent.Add(request);
            if (ThrowOn != null && request.GetType() == ThrowOnType && _thrown < ThrowTimes)
            {
                _thrown++;
                throw ThrowOn;
            }
            switch (request)
            {
                case DescribeDomainsRequest:
                    return Task.FromResult<object>(new DescribeDomainsResponse
                    {
                        Domains = Brief.ToArray(),
                        TotalNumber = (long)Brief.Count,
                    });
                case DescribeDomainsConfigRequest dcfg:
                    LastConfigFilters = dcfg.Filters;
                    // a filtered single-domain read returns just that domain; paged reads return all
                    var host = dcfg.Filters?.FirstOrDefault()?.Value?.FirstOrDefault();
                    var hits = host == null
                        ? Details
                        : Details.Where(d => string.Equals(d.Domain, host, StringComparison.OrdinalIgnoreCase)).ToList();
                    return Task.FromResult<object>(new DescribeDomainsConfigResponse
                    {
                        Domains = hits.ToArray(),
                        TotalNumber = (long)hits.Count,
                    });
                case UpdateDomainConfigRequest u:
                    LastUpdate = u;
                    return Task.FromResult<object>(new UpdateDomainConfigResponse());
                default:
                    throw new InvalidOperationException($"unexpected request {request.GetType().Name}");
            }
        }

        public List<object> Of<T>() => Sent.Where(r => r is T).ToList();
    }

    private static TencentCdnClient TxSvc(FakeTxCdn fake) => new(fake.Handle);

    // TC1: provider shape: tencentcloud, hosting-first, cdn: grant names
    [Fact]
    public void TC1_TxCdn_ProviderShape()
    {
        var cdn = new TencentCdnClient();
        Assert.Equal("tencentcloud", cdn.ProviderType);
        Assert.True(cdn.RequiresHostingCertificate);
        Assert.Equal("cdn:DescribeDomains", cdn.ActionForStep(SyncCodes.StepCdnMatch));
        Assert.Equal("cdn:UpdateDomainConfig", cdn.ActionForStep(SyncCodes.StepCdnHttps));
    }

    // TC2: QueryDomainsAsync joins run status (DescribeDomains) with the HTTPS switch (DescribeDomainsConfig)
    [Fact]
    public async Task TC2_TxCdn_Query_JoinsStatusAndSwitch()
    {
        var fake = new FakeTxCdn
        {
            Brief = new List<BriefDomain>
            {
                new() { Domain = "a.example.com", Status = "online" },
                new() { Domain = "b.example.com", Status = "offline" },
            },
            Details = new List<DetailDomain>
            {
                new() { Domain = "a.example.com", Https = new Https { Switch = "on" } },
                new() { Domain = "b.example.com", Https = new Https { Switch = "off" } },
            },
        };
        var list = await TxSvc(fake).QueryDomainsAsync(Cred());
        Assert.Equal(("a.example.com", "online", 1), list[0]);
        Assert.Equal(("b.example.com", "offline", 0), list[1]);
    }

    // TC3: binding is read-modify-write: the read-back Https is patched (Switch=on, CertId) and echoed with Origin
    [Fact]
    public async Task TC3_TxCdn_Update_ReadModifyWrite()
    {
        var origin = new Origin { OriginType = "ipaddr", BackupOrigins = new[] { "1.2.3.4" } };
        var fake = new FakeTxCdn
        {
            Details = new List<DetailDomain>
            {
                new()
                {
                    Domain = "a.example.com",
                    Area = "global",
                    Origin = origin,
                    Https = new Https { Switch = "off", Http2 = "on", CertInfo = new ServerCert { CertName = "old" } },
                },
            },
        };
        var results = await TxSvc(fake).UpdateHttpsCertificateAsync(Cred(), new[] { "a.example.com" }, new CdnBinding("certowl-a", "cert-abc", "FULL", "KEY"));
        Assert.Equal("success", results[0].Status);
        // the live API only accepts the filter field name "domain"; "name" is rejected
        Assert.Equal("domain", fake.LastConfigFilters![0].Name);
        Assert.Equal(new[] { "a.example.com" }, fake.LastConfigFilters[0].Value);
        var u = fake.LastUpdate!;
        Assert.Equal("a.example.com", u.Domain);
        Assert.Equal("global", u.Area);
        Assert.Same(origin, u.Origin);
        Assert.Equal("on", u.Https!.Switch);
        Assert.Equal("cert-abc", u.Https.CertInfo!.CertId);
        Assert.Equal("on", u.Https.Http2); // untouched fields ride along
        Assert.Equal("old", u.Https.CertInfo.CertName);
    }

    // TC4: a host missing from the config read reports failed without sending an update
    [Fact]
    public async Task TC4_TxCdn_Update_MissingDomain()
    {
        var fake = new FakeTxCdn { Details = new List<DetailDomain>() };
        var results = await TxSvc(fake).UpdateHttpsCertificateAsync(Cred(), new[] { "gone.example.com" }, Binding());
        Assert.Equal("failed", Assert.Single(results).Status);
        Assert.Empty(fake.Of<UpdateDomainConfigRequest>());
    }

    // TC5: Tencent exception mapping shared with the DNS provider, endpoint is the CDN one
    [Fact]
    public void TC5_TxCdn_DescribeError()
    {
        var cdn = new TencentCdnClient();
        var denied = new TencentCloudSDKException("denied", "UnauthorizedOperation", "req-1");
        var (c1, a1) = cdn.DescribeError(denied, SyncCodes.StepCdnHttps);
        Assert.Equal(DnsCheckCodes.ErrHttpForbidden, c1);
        Assert.Equal("cdn:UpdateDomainConfig", a1["action"]);
        var net = new TencentCloudSDKException("down", new System.Net.Http.HttpRequestException("refused"));
        var (c2, a2) = cdn.DescribeError(net, SyncCodes.StepCdnMatch);
        Assert.Equal(DnsCheckCodes.ErrNetwork, c2);
        Assert.Equal("cdn.tencentcloudapi.com", a2["endpoints"]);
    }

    // TC6: a transient network drop on a CDN read is retried, not surfaced
    [Fact]
    public async Task TC6_TxCdn_Query_TransientNetwork_RetriesThenPasses()
    {
        var fake = new FakeTxCdn
        {
            ThrowOn = new TencentCloudSDKException("API request failed", new System.Net.Http.HttpRequestException("ssl drop")),
            ThrowOnType = typeof(DescribeDomainsConfigRequest),
            ThrowTimes = 2,
        };
        var delays = 0;
        var cdn = TxSvc(fake);
        cdn.RetryDelay = (_, _) => { delays++; return Task.CompletedTask; };
        var list = await cdn.QueryDomainsAsync(Cred());
        Assert.Empty(list);
        Assert.Equal(2, delays);
        Assert.Equal(3, fake.Of<DescribeDomainsConfigRequest>().Count);
    }

    // ---------- DI ----------

    // D1: all three CDN clients resolve, one per provider type
    [Fact]
    public void D1_DI_AllCdnClientsResolve()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<ICdnClient, HuaweiCloudCdnClient>();
        services.AddScoped<ICdnClient, AliyunCdnClient>();
        services.AddScoped<ICdnClient, TencentCdnClient>();
        var sp = services.BuildServiceProvider();
        var list = sp.GetServices<ICdnClient>().ToList();
        Assert.Equal(3, list.Count);
        Assert.Contains(list, c => c.ProviderType == "huaweicloud");
        Assert.Contains(list, c => c.ProviderType == "aliyun");
        Assert.Contains(list, c => c.ProviderType == "tencentcloud");
    }
}
