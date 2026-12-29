using AlibabaCloud.SDK.Cdn20180510.Models;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;

namespace CertOwl.CloudPlatforms.Aliyun;

/// <summary>
/// Alibaba Cloud CDN client on the official V2 SDK (AlibabaCloud.SDK.Cdn20180510). Request and
/// response shapes verified against SDK 8.2.0 by reflection. CDN is a central service
/// (endpoint cdn.aliyuncs.com): the credential's Region field is not used.
/// Discovery: DescribeUserDomains lists every accelerated domain (not only HTTPS-enabled ones)
/// with DomainStatus and SslProtocol (on/off) — domains with the switch off are enabled and
/// bound by the update call, so the console switch is never a prerequisite.
/// Binding: SetCdnDomainSSLCertificate{SSLProtocol=on, CertType=cas, CertId, CertRegion} points
/// the domain at a certificate in CAS hosting — the same hosting-first form as Huawei Cloud
/// (cert_name + scm id) and Tencent Cloud (CertId), so RequiresHostingCertificate is true.
/// CertType=cas requires CertId (numeric, from the completed hosting sync) and CertRegion
/// (cn-hangzhou: the CAS central region). The RAM action prefix for CDN is cdn.
/// Errors surface as Tea exceptions; mapping lives in <see cref="AliyunTeaErrors"/>.
/// </summary>
internal class AliyunCdnClient : ICdnClient
{
    private const string Endpoint = "cdn.aliyuncs.com";

    // CAS central region, required by the certType=cas binding track.
    private const string CasCertRegion = "cn-hangzhou";

    // Test seam: receives each request object and returns its response (recording fake).
    internal delegate Task<object> SendHandler(object request);

    private readonly SendHandler? _sender;

    /// <summary>Constructor.</summary>
    public AliyunCdnClient()
    {
    }

    // Test seam: records requests and replays canned responses instead of calling the network.
    internal AliyunCdnClient(SendHandler sender)
    {
        _sender = sender;
    }

    /// <inheritdoc />
    public string ProviderType => "aliyun";

    /// <inheritdoc />
    public bool RequiresHostingCertificate => true;

    /// <inheritdoc />
    public string? ActionForStep(string step) => step switch
    {
        SyncCodes.StepCdnMatch => "cdn:DescribeUserDomains",
        SyncCodes.StepCdnHttps => "cdn:SetCdnDomainSSLCertificate",
        _ => null,
    };

    /// <inheritdoc />
    public (string Code, Dictionary<string, string> Args) DescribeError(Exception e, string? step) =>
        AliyunTeaErrors.Describe(e, ActionForStep(step!), Endpoint);

    /// <inheritdoc />
    public async Task<IReadOnlyList<(string Domain, string Status, int HttpsSwitch)>> QueryDomainsAsync(DnsAuthConfig credential, CancellationToken ct = default)
    {
        var hosts = new List<(string, string, int)>();
        var page = 1;
        const int size = 200;
        while (true)
        {
            var resp = await Send<DescribeUserDomainsResponse>(credential, new DescribeUserDomainsRequest
            {
                PageNumber = page,
                PageSize = size,
            });
            var items = resp.Body?.Domains?.PageData ?? new List<DescribeUserDomainsResponseBody.DescribeUserDomainsResponseBodyDomains.DescribeUserDomainsResponseBodyDomainsPageData>();
            foreach (var d in items)
                if (!string.IsNullOrEmpty(d.DomainName))
                    hosts.Add((d.DomainName!, d.DomainStatus ?? string.Empty, d.SslProtocol == "on" ? 1 : 0));
            var total = resp.Body?.TotalCount ?? 0;
            if ((long)page * size >= total || items.Count == 0)
                break;
            page++;
        }
        return hosts;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<(string Domain, string Status, string Reason)>> UpdateHttpsCertificateAsync(DnsAuthConfig credential, IReadOnlyList<string> hosts, CdnBinding binding, CancellationToken ct = default)
    {
        // one call per domain; the binding references the CAS-hosted certificate by id
        var results = new List<(string, string, string)>();
        foreach (var host in hosts)
        {
            await Send<SetCdnDomainSSLCertificateResponse>(credential, new SetCdnDomainSSLCertificateRequest
            {
                DomainName = host,
                SSLProtocol = "on",
                CertType = "cas",
                CertId = long.Parse(binding.HostingCertId),
                CertRegion = CasCertRegion,
            });
            results.Add((host, "success", string.Empty));
        }
        return results;
    }

    // Sends one request: through the recording seam in tests, through the SDK client otherwise.
    private async Task<T> Send<T>(DnsAuthConfig credential, object request)
    {
        if (_sender != null)
            return (T)await _sender(request);
        var client = new AlibabaCloud.SDK.Cdn20180510.Client(new AlibabaCloud.OpenApiClient.Models.Config
        {
            AccessKeyId = credential.AccessKeyId,
            AccessKeySecret = credential.AccessKeySecret,
            Endpoint = Endpoint,
        });
        return request switch
        {
            DescribeUserDomainsRequest r => (T)(object)await client.DescribeUserDomainsAsync(r),
            SetCdnDomainSSLCertificateRequest r => (T)(object)await client.SetCdnDomainSSLCertificateAsync(r),
            _ => throw new InvalidOperationException($"Unexpected request type {request.GetType().Name}"),
        };
    }
}
