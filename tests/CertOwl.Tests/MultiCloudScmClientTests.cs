using AlibabaCloud.SDK.Cas20200407.Models;
using CertOwl.CloudPlatforms.Aliyun;
using CertOwl.CloudPlatforms.HuaweiCloud;
using CertOwl.CloudPlatforms.TencentCloud;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using CertOwl.Services;
using Microsoft.Extensions.DependencyInjection;
using Tea;
using TencentCloud.Common;
using TencentCloud.Ssl.V20191205.Models;

namespace CertOwl.Tests;

public class MultiCloudScmClientTests
{
    private static DnsAuthConfig Cred() =>
        new() { ProviderType = "aliyun", AccessKeyId = "ak-test", AccessKeySecret = "sk-test", Name = "t", Region = "" };

    // ---------- Alibaba Cloud CAS ----------

    private sealed class FakeCas
    {
        public List<object> Sent { get; } = new();
        public Func<ListUserCertificateOrderRequest, ListUserCertificateOrderResponse> ListResponder { get; set; }
            = _ => OrderPage();
        public Exception? ThrowOn { get; set; }
        public Type? ThrowOnType { get; set; }
        public string? UploadedName { get; private set; }
        public string? UploadedCert { get; private set; }
        public long? DeletedId { get; private set; }

        public Task<object> Handle(object request)
        {
            Sent.Add(request);
            if (ThrowOn != null && request.GetType() == ThrowOnType)
                throw ThrowOn;
            switch (request)
            {
                case ListUserCertificateOrderRequest l:
                    return Task.FromResult<object>(ListResponder(l));
                case UploadUserCertificateRequest u:
                    UploadedName = u.Name;
                    UploadedCert = u.Cert;
                    return Task.FromResult<object>(new UploadUserCertificateResponse
                    {
                        Body = new UploadUserCertificateResponseBody { CertId = 9001 },
                    });
                case DeleteUserCertificateRequest d:
                    DeletedId = d.CertId;
                    return Task.FromResult<object>(new DeleteUserCertificateResponse
                    {
                        Body = new DeleteUserCertificateResponseBody(),
                    });
                default:
                    throw new InvalidOperationException($"unexpected request {request.GetType().Name}");
            }
        }

        public List<object> Of<T>() => Sent.Where(r => r is T).ToList();

        public static ListUserCertificateOrderResponse OrderPage(
            params (long Id, string Name)[] items)
        {
            var body = new ListUserCertificateOrderResponseBody { TotalCount = items.Length, ShowSize = 50, CurrentPage = 1 };
            var list = new List<ListUserCertificateOrderResponseBody.ListUserCertificateOrderResponseBodyCertificateOrderList>();
            foreach (var (id, name) in items)
                list.Add(new ListUserCertificateOrderResponseBody.ListUserCertificateOrderResponseBodyCertificateOrderList
                {
                    CertificateId = id,
                    Name = name,
                });
            body.CertificateOrderList = list;
            return new ListUserCertificateOrderResponse { Body = body };
        }
    }

    private static AliyunCasScmClient CasSvc(FakeCas fake) => new(fake.Handle);

    // C1: ProviderType is "aliyun", region not required, effective region is the central one
    [Fact]
    public void C1_Cas_ProviderShape()
    {
        var scm = new AliyunCasScmClient();
        Assert.Equal("aliyun", scm.ProviderType);
        Assert.False(scm.RegionRequired);
        Assert.Equal("cn-hangzhou", scm.EffectiveRegion(Cred()));
    }

    // C2: grant names use the yundun-cert RAM prefix
    [Fact]
    public void C2_Cas_GrantNames()
    {
        var scm = new AliyunCasScmClient();
        Assert.Equal("yundun-cert:ListUserCertificateOrder", scm.ActionForStep(SyncCodes.StepScmList));
        Assert.Equal("yundun-cert:UploadUserCertificate", scm.ActionForStep(SyncCodes.StepScmImport));
        Assert.Equal("yundun-cert:DeleteUserCertificate", scm.ActionForStep(SyncCodes.StepScmDeleteOld));
    }

    // C3: ImportAsync uploads name + full chain + key and returns the numeric id as a string
    [Fact]
    public async Task C3_Cas_Import_SendsChainReturnsId()
    {
        var fake = new FakeCas();
        var id = await CasSvc(fake).ImportAsync(Cred(), "certowl-example.com", "LEAF", "KEY", "CHAIN");
        Assert.Equal("9001", id);
        var up = Assert.Single(fake.Of<UploadUserCertificateRequest>().Cast<UploadUserCertificateRequest>());
        Assert.Equal("certowl-example.com", up.Name);
        Assert.Equal("LEAFCHAIN", up.Cert);
        Assert.Equal("KEY", up.Key);
    }

    // C3b: Import removes the same-name certificates first - CAS rejects a duplicate upload name
    [Fact]
    public async Task C3b_Cas_Import_DeletesSameNameFirst()
    {
        var fake = new FakeCas
        {
            ListResponder = _ => FakeCas.OrderPage((7001, "certowl-example.com"), (7002, "other.com")),
        };
        var id = await CasSvc(fake).ImportAsync(Cred(), "certowl-example.com", "LEAF", "KEY", "CHAIN");
        Assert.Equal("9001", id);
        Assert.Equal(7001, fake.DeletedId);
        var up = Assert.Single(fake.Of<UploadUserCertificateRequest>().Cast<UploadUserCertificateRequest>());
        Assert.Equal("certowl-example.com", up.Name);
    }

    // C4: ListAsync pages over the UPLOAD order list
    [Fact]
    public async Task C4_Cas_List_Paginates()
    {
        var fake = new FakeCas
        {
            ListResponder = r =>
            {
                var body = new ListUserCertificateOrderResponseBody
                {
                    TotalCount = 120,
                    ShowSize = 50,
                    CurrentPage = r.CurrentPage,
                    CertificateOrderList = new List<ListUserCertificateOrderResponseBody.ListUserCertificateOrderResponseBodyCertificateOrderList>(),
                };
                var n = r.CurrentPage == 3 ? 20 : 50;
                for (var i = 0L; i < n; i++)
                    body.CertificateOrderList.Add(new ListUserCertificateOrderResponseBody.ListUserCertificateOrderResponseBodyCertificateOrderList
                    {
                        CertificateId = (r.CurrentPage ?? 1) * 100 + i,
                        Name = $"cert-{r.CurrentPage}-{i}",
                    });
                return new ListUserCertificateOrderResponse { Body = body };
            },
        };
        var list = await CasSvc(fake).ListAsync(Cred());
        Assert.Equal(120, list.Count);
        Assert.Equal(3, fake.Of<ListUserCertificateOrderRequest>().Count);
    }

    // C5: DeleteAsync parses the numeric id
    [Fact]
    public async Task C5_Cas_Delete_ParsesId()
    {
        var fake = new FakeCas();
        await CasSvc(fake).DeleteAsync(Cred(), "9001");
        Assert.Equal(9001, fake.DeletedId);
    }

    // C6: Tea 403/Forbidden maps to ERR.HTTP_FORBIDDEN with the grant hint
    [Fact]
    public void C6_Cas_DescribeError_Forbidden()
    {
        var ex = new TeaException(new Dictionary<string, object>
        {
            ["code"] = "Forbidden.NoPermission",
            ["message"] = "no permission",
            ["statusCode"] = 403,
        });
        var (code, args) = AliyunCasScmClient.DescribeErrorStatic(ex, "yundun-cert:UploadUserCertificate");
        Assert.Equal(DnsCheckCodes.ErrHttpForbidden, code);
        Assert.Equal("yundun-cert:UploadUserCertificate", args["action"]);
    }

    // C6b: a duplicate upload name maps to ERR.NAME_REPEAT (the import already retries around it)
    [Fact]
    public void C6b_Cas_DescribeError_NameRepeat()
    {
        var ex = new TeaException(new Dictionary<string, object>
        {
            ["code"] = "NameRepeat",
            ["message"] = "\u540d\u79f0\u91cd\u590d",
            ["statusCode"] = 400,
        });
        var (code, args) = AliyunCasScmClient.DescribeErrorStatic(ex, "yundun-cert:UploadUserCertificate");
        Assert.Equal(DnsCheckCodes.ErrNameRepeat, code);
        Assert.Equal("NameRepeat", args["provider_error_code"]);
    }

    // C7: Tea ak/sk errors map to ERR.CREDENTIAL with cause
    [Fact]
    public void C7_Cas_DescribeError_Credential()
    {
        var sig = new TeaException(new Dictionary<string, object> { ["code"] = "SignatureDoesNotMatch", ["message"] = "bad sk" });
        var (c1, a1) = AliyunCasScmClient.DescribeErrorStatic(sig, null);
        Assert.Equal(DnsCheckCodes.ErrCredential, c1);
        Assert.Equal("sk", a1["cause"]);
        var ak = new TeaException(new Dictionary<string, object> { ["code"] = "InvalidAccessKeyId.NotFound", ["message"] = "no ak" });
        var (c2, a2) = AliyunCasScmClient.DescribeErrorStatic(ak, null);
        Assert.Equal(DnsCheckCodes.ErrCredential, c2);
        Assert.Equal("ak", a2["cause"]);
    }

    // C8: TeaUnretryableException maps to ERR.NETWORK with the CAS endpoint
    [Fact]
    public void C8_Cas_DescribeError_Network()
    {
        var ex = new TeaUnretryableException(null!, new System.Net.Http.HttpRequestException("refused"));
        var (code, args) = AliyunCasScmClient.DescribeErrorStatic(ex, null);
        Assert.Equal(DnsCheckCodes.ErrNetwork, code);
        Assert.Equal("cas.aliyuncs.com", args["endpoints"]);
    }

    // C9: generic Tea business errors map to ERR.HTTP with the provider code
    [Fact]
    public void C9_Cas_DescribeError_GenericHttp()
    {
        var ex = new TeaException(new Dictionary<string, object>
        {
            ["code"] = "InvalidParameter",
            ["message"] = "bad cert",
            ["statusCode"] = 400,
        });
        var (code, args) = AliyunCasScmClient.DescribeErrorStatic(ex, null);
        Assert.Equal(DnsCheckCodes.ErrHttp, code);
        Assert.Equal("InvalidParameter", args["provider_error_code"]);
    }

    // ---------- Tencent Cloud SSL ----------

    private sealed class FakeSsl
    {
        public List<object> Sent { get; } = new();
        public Func<DescribeCertificatesRequest, Certificates[]> Responder { get; set; } = _ => Array.Empty<Certificates>();
        public Exception? ThrowOn { get; set; }
        public Type? ThrowOnType { get; set; }
        public int ThrowTimes { get; set; } = 1;
        private int _thrown;
        public string? UploadedAlias { get; private set; }
        public string? UploadedPublicKey { get; private set; }
        public string? UploadedPrivateKey { get; private set; }
        public string? DeletedCertificateId { get; private set; }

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
                case DescribeCertificatesRequest d:
                    return Task.FromResult<object>(new DescribeCertificatesResponse
                    {
                        Certificates = Responder(d),
                        TotalCount = (ulong)Responder(d).Length,
                    });
                case UploadCertificateRequest u:
                    UploadedAlias = u.Alias;
                    UploadedPublicKey = u.CertificatePublicKey;
                    UploadedPrivateKey = u.CertificatePrivateKey;
                    return Task.FromResult<object>(new UploadCertificateResponse { CertificateId = "cert-abc" });
                case DeleteCertificateRequest del:
                    DeletedCertificateId = del.CertificateId;
                    return Task.FromResult<object>(new DeleteCertificateResponse());
                default:
                    throw new InvalidOperationException($"unexpected request {request.GetType().Name}");
            }
        }

        public List<object> Of<T>() => Sent.Where(r => r is T).ToList();

        public static Certificates[] Rows(params (string Id, string Alias)[] items) =>
            items.Select(i => new Certificates { CertificateId = i.Id, Alias = i.Alias }).ToArray();
    }

    private static TencentSslScmClient SslSvc(FakeSsl fake) => new(fake.Handle);

    // S1: ProviderType is "tencentcloud", region not required, effective region is ap-guangzhou
    [Fact]
    public void S1_Ssl_ProviderShape()
    {
        var scm = new TencentSslScmClient();
        Assert.Equal("tencentcloud", scm.ProviderType);
        Assert.False(scm.RegionRequired);
        Assert.Equal("ap-guangzhou", scm.EffectiveRegion(Cred()));
    }

    // S2: grant names use the ssl CAM prefix
    [Fact]
    public void S2_Ssl_GrantNames()
    {
        var scm = new TencentSslScmClient();
        Assert.Equal("ssl:DescribeCertificates", scm.ActionForStep(SyncCodes.StepScmList));
        Assert.Equal("ssl:UploadCertificate", scm.ActionForStep(SyncCodes.StepScmImport));
        Assert.Equal("ssl:DeleteCertificate", scm.ActionForStep(SyncCodes.StepScmDeleteOld));
    }

    // S3: ImportAsync uploads Alias + full chain in one public-key field and returns the string id
    [Fact]
    public async Task S3_Ssl_Import_SendsChainReturnsId()
    {
        var fake = new FakeSsl();
        var id = await SslSvc(fake).ImportAsync(Cred(), "certowl-example.com", "LEAF", "KEY", "CHAIN");
        Assert.Equal("cert-abc", id);
        var up = Assert.Single(fake.Of<UploadCertificateRequest>().Cast<UploadCertificateRequest>());
        Assert.Equal("certowl-example.com", up.Alias);
        Assert.Equal("LEAF\nCHAIN", up.CertificatePublicKey);
        Assert.Equal("KEY", up.CertificatePrivateKey);
    }

    // S4: ListAsync lists uploaded certificates only and pages by limit
    [Fact]
    public async Task S4_Ssl_List_PagesUploaded()
    {
        var fake = new FakeSsl
        {
            Responder = r =>
            {
                var n = r.Offset == 0 ? 100 : 30;
                return Enumerable.Range(0, n)
                    .Select(i => new Certificates { CertificateId = $"{r.Offset}-{i}", Alias = $"a-{r.Offset}-{i}" })
                    .ToArray();
            },
        };
        var list = await SslSvc(fake).ListAsync(Cred());
        Assert.Equal(130, list.Count);
        var reqs = fake.Of<DescribeCertificatesRequest>().Cast<DescribeCertificatesRequest>().ToList();
        Assert.Equal(2, reqs.Count);
        Assert.All(reqs, r => Assert.Equal((long?)1, r.Upload));
    }

    // S5: DeleteAsync passes the string id
    [Fact]
    public async Task S5_Ssl_Delete_PassesId()
    {
        var fake = new FakeSsl();
        await SslSvc(fake).DeleteAsync(Cred(), "cert-abc");
        Assert.Equal("cert-abc", fake.DeletedCertificateId);
    }

    // S6: Tencent exception mapping is shared with the DNS provider (UnauthorizedOperation -> forbidden,
    // network -> the SSL endpoint hint)
    [Fact]
    public void S6_Ssl_DescribeError_SharedMapping()
    {
        var ex = new TencentCloudSDKException("denied", "UnauthorizedOperation", "req-9");
        var (code, args) = new TencentSslScmClient().DescribeError(ex, null, SyncCodes.StepScmImport);
        Assert.Equal(DnsCheckCodes.ErrHttpForbidden, code);
        Assert.Equal("ssl:UploadCertificate", args["action"]);
        var net = new TencentCloudSDKException("down", new System.Net.Http.HttpRequestException("refused"));
        var (netCode, netArgs) = new TencentSslScmClient().DescribeError(net, null, SyncCodes.StepScmList);
        Assert.Equal(DnsCheckCodes.ErrNetwork, netCode);
        Assert.Equal("sslv2.tencentcloudapi.com", netArgs["endpoints"]);
    }

    // S7: a transient network drop on the SSL store call is retried, not surfaced
    [Fact]
    public async Task S7_Ssl_List_TransientNetwork_RetriesThenPasses()
    {
        var fake = new FakeSsl
        {
            ThrowOn = new TencentCloudSDKException("API request failed", new System.Net.Http.HttpRequestException("ssl drop")),
            ThrowOnType = typeof(DescribeCertificatesRequest),
            ThrowTimes = 2,
        };
        var delays = 0;
        var scm = SslSvc(fake);
        scm.RetryDelay = (_, _) => { delays++; return Task.CompletedTask; };
        var list = await scm.ListAsync(Cred());
        Assert.Empty(list);
        Assert.Equal(2, delays);
        Assert.Equal(3, fake.Of<DescribeCertificatesRequest>().Count);
    }

    // S8: when the retries are exhausted the network failure still surfaces
    [Fact]
    public async Task S8_Ssl_List_NetworkDown_FailsAfterRetries()
    {
        var fake = new FakeSsl
        {
            ThrowOn = new TencentCloudSDKException("API request failed", new System.Net.Http.HttpRequestException("ssl drop")),
            ThrowOnType = typeof(DescribeCertificatesRequest),
            ThrowTimes = int.MaxValue,
        };
        var delays = 0;
        var scm = SslSvc(fake);
        scm.RetryDelay = (_, _) => { delays++; return Task.CompletedTask; };
        await Assert.ThrowsAsync<TencentCloudSDKException>(() => scm.ListAsync(Cred()));
        Assert.Equal(2, delays);
        Assert.Equal(3, fake.Of<DescribeCertificatesRequest>().Count);
    }

    // S9: API-level errors (an ErrorCode present) are never retried
    [Fact]
    public async Task S9_Ssl_List_ApiError_NotRetried()
    {
        var fake = new FakeSsl
        {
            ThrowOn = new TencentCloudSDKException("inner error", "InternalError", "req-10"),
            ThrowOnType = typeof(DescribeCertificatesRequest),
        };
        var delays = 0;
        var scm = SslSvc(fake);
        scm.RetryDelay = (_, _) => { delays++; return Task.CompletedTask; };
        await Assert.ThrowsAsync<TencentCloudSDKException>(() => scm.ListAsync(Cred()));
        Assert.Equal(0, delays);
        Assert.Single(fake.Of<DescribeCertificatesRequest>());
    }

    // S10: PEM blocks are joined with newlines and CRLF is normalised to LF on the wire
    [Fact]
    public async Task S10_Ssl_Import_NormalizesPemBlocks()
    {
        var fake = new FakeSsl();
        var key = "-----BEGIN EC PRIVATE KEY-----\r\nQUJD\r\n-----END EC PRIVATE KEY-----\r\n";
        await SslSvc(fake).ImportAsync(Cred(), "n", "LEAF", key, "CHAIN");
        var up = Assert.Single(fake.Of<UploadCertificateRequest>().Cast<UploadCertificateRequest>());
        Assert.Equal("LEAF\nCHAIN", up.CertificatePublicKey);
        Assert.Equal("-----BEGIN EC PRIVATE KEY-----\nQUJD\n-----END EC PRIVATE KEY-----", up.CertificatePrivateKey);
    }

    // ---------- DI ----------

    // D1: all three hosting clients resolve, one per provider type
    [Fact]
    public void D1_DI_AllScmClientsResolve()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<IScmClient, HuaweiCloudScmClient>();
        services.AddScoped<IScmClient, AliyunCasScmClient>();
        services.AddScoped<IScmClient, TencentSslScmClient>();
        var sp = services.BuildServiceProvider();
        var list = sp.GetServices<IScmClient>().ToList();
        Assert.Equal(3, list.Count);
        Assert.Contains(list, c => c.ProviderType == "huaweicloud");
        Assert.Contains(list, c => c.ProviderType == "aliyun");
        Assert.Contains(list, c => c.ProviderType == "tencentcloud");
    }
}
