using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using HuaweiCloud.SDK.Cdn.V1;
using HuaweiCloud.SDK.Cdn.V1.Model;
using HuaweiCloud.SDK.Core;
using HuaweiCloud.SDK.Core.Auth;
using CdnClientV2 = HuaweiCloud.SDK.Cdn.V2.CdnClient;
using CdnV2 = HuaweiCloud.SDK.Cdn.V2.Model;

namespace CertOwl.CloudPlatforms.HuaweiCloud;

/// <summary>
/// Huawei Cloud CDN client on the official SDK (HuaweiCloud.SDK.Cdn 3.1.216).
/// Both calls are SDK-native: ListDomains (GET /v1.0/cdn/domains, grant
/// cdn:configuration:queryDomainList) lists every accelerated domain with run status and HTTPS
/// switch — HTTPS-enabled-only APIs are blind to domains with the switch off, so discovery must
/// come from here; the orchestrator keeps the running ones covered by the certificate's domain
/// entity. UpdateDomainMultiCertificates (PUT /v1.1/cdn/domains/config-https-info, grant
/// cdn:configuration:batchModifyHttpsConf, one domain per call) sets https_switch=1 and binds
/// certificate_type=2 (SCM-hosted) by cert_name + scm_certificate_id — cert_name alone is rejected
/// with CDN.0001 — which enables HTTPS, takes over self-managed certificates and renews hosted
/// ones in a single call. Only the SDK's V2 request model carries scm_certificate_id (the V1
/// model predates it), and V2's response Result is a public model, so the V1 path is not used.
/// CDN is a GLOBAL service, independent of the DNS credential's region: the SDK's China region
/// (cn-north-1, the only China entry in its catalog) maps to the single endpoint
/// https://cdn.myhuaweicloud.com — verified working end to end. The v1.0 APIs take
/// GlobalCredentials — no project id, no IAM.
/// </summary>
internal class HuaweiCloudCdnClient : ICdnClient
{
    /// <summary>China-wide CDN service region (global CDN; the credential's DNS region is irrelevant here).</summary>
    public const string CdnServiceRegion = "cn-north-1";

    /// <inheritdoc />
    public string ProviderType => "huaweicloud";

    /// <inheritdoc />
    public bool RequiresHostingCertificate => true;

    /// <inheritdoc />
    public string? ActionForStep(string step) => step switch
    {
        SyncCodes.StepCdnMatch => "cdn:configuration:queryDomainList",
        SyncCodes.StepCdnHttps => "cdn:configuration:batchModifyHttpsConf",
        _ => null,
    };

    /// <inheritdoc />
    public (string Code, Dictionary<string, string> Args) DescribeError(Exception e, string? step) =>
        HuaweiCloudDnsProvider.DescribeError(e, CdnServiceRegion, ActionForStep(step!), "cdn.myhuaweicloud.com");

    private static CdnClient BuildClient(DnsAuthConfig credential) =>
        CdnClient.NewBuilder()
            .WithCredential(new GlobalCredentials(credential.AccessKeyId, credential.AccessKeySecret))
            .WithRegion(CdnRegion.ValueOf(CdnServiceRegion))
            .WithHttpConfig(HttpConfig.GetDefaultConfig())
            .Build();

    // the V2 client serves the V2 model set (scm_certificate_id, public Result); same endpoint and credentials
    private static CdnClientV2 BuildClientV2(DnsAuthConfig credential) =>
        CdnClientV2.NewBuilder()
            .WithCredential(new GlobalCredentials(credential.AccessKeyId, credential.AccessKeySecret))
            .WithRegion(CdnRegion.ValueOf(CdnServiceRegion))
            .WithHttpConfig(HttpConfig.GetDefaultConfig())
            .Build();

    /// <inheritdoc />
    public async Task<IReadOnlyList<(string Domain, string Status, int HttpsSwitch)>> QueryDomainsAsync(DnsAuthConfig credential, CancellationToken ct = default)
    {
        var client = BuildClient(credential);
        var hosts = new List<(string, string, int)>();
        var pageNumber = 1;
        const int pageSize = 100;
        while (true)
        {
            var req = new ListDomainsRequest { PageSize = pageSize, PageNumber = pageNumber };
            var resp = await Task.Run(() => client.ListDomains(req), ct);
            foreach (var d in resp.Domains ?? new List<Domains>())
                if (!string.IsNullOrEmpty(d.DomainName))
                    hosts.Add((d.DomainName!, d.DomainStatus ?? string.Empty, d.HttpsStatus ?? -1));
            var total = resp.Total ?? 0;
            if ((long)pageNumber * pageSize >= total || (resp.Domains?.Count ?? 0) == 0)
                break;
            pageNumber++;
        }
        return hosts;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<(string Domain, string Status, string Reason)>> UpdateHttpsCertificateAsync(DnsAuthConfig credential, IReadOnlyList<string> hosts, CdnBinding binding, CancellationToken ct = default)
    {
        var client = BuildClientV2(credential);
        // one domain per call (the request body carries a single domain)
        var results = new List<(string Domain, string Status, string Reason)>();
        foreach (var host in hosts)
        {
            var req = new CdnV2.UpdateDomainMultiCertificatesRequest
            {
                Body = new CdnV2.UpdateDomainMultiCertificatesRequestBody
                {
                    // https_switch=1 on; certificate_type=2 means a cloud-hosted (SCM) certificate.
                    // cert_name alone is rejected with CDN.0001: scm_certificate_id is required too (live-verified).
                    Https = new CdnV2.UpdateDomainMultiCertificatesRequestBodyContent
                    {
                        DomainName = host,
                        HttpsSwitch = 1,
                        CertificateType = 2,
                        CertName = binding.CertName,
                        ScmCertificateId = binding.HostingCertId,
                    },
                },
            };
            var resp = await Task.Run(() => client.UpdateDomainMultiCertificates(req), ct);
            foreach (var r in resp.Result ?? new List<CdnV2.UpdateDomainMultiCertificatesResponseBodyResult>())
                results.Add((r.DomainName ?? host, r.Status ?? string.Empty, r.Reason ?? string.Empty));
            if (resp.Result == null || resp.Result.Count == 0)
                results.Add((host, "success", string.Empty));
        }
        return results;
    }
}
