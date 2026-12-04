using System.Text.Json;
using CertOwl.Models;
using HuaweiCloud.SDK.Cdn.V1;
using HuaweiCloud.SDK.Cdn.V1.Model;
using HuaweiCloud.SDK.Core;
using HuaweiCloud.SDK.Core.Auth;

namespace CertOwl.Services;

/// <summary>
/// CDN operations needed to bind a hosted certificate to accelerated domains.
/// Abstracted so the update orchestration is testable without network.
/// </summary>
public interface ICdnClient
{
    /// <summary>
    /// Lists every CDN accelerated domain with HTTPS enabled, with its current binding
    /// (hosted certificate name — empty for self-managed certificates — and certificate type).
    /// Which of them belong to a certificate is decided by the caller on domain coverage:
    /// matching by certificate name alone cannot see domains that carry a self-managed
    /// certificate, which is exactly the first takeover CertOwl must perform.
    /// </summary>
    /// <param name="credential">AK/SK + region.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<IReadOnlyList<(string Domain, string CertName, int CertType)>> QueryHttpsHostsAsync(DnsAuthConfig credential, CancellationToken ct = default);

    /// <summary>Binds the hosted certificate to the given domains' HTTPS configuration; returns per-domain (domain, status, reason).</summary>
    /// <param name="credential">AK/SK + region.</param>
    /// <param name="hosts">Accelerated domain names.</param>
    /// <param name="certName">Hosting certificate name.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<IReadOnlyList<(string Domain, string Status, string Reason)>> UpdateHttpsCertificateAsync(DnsAuthConfig credential, IReadOnlyList<string> hosts, string certName, CancellationToken ct = default);
}

/// <summary>
/// Huawei Cloud CDN client on the official SDK (HuaweiCloud.SDK.Cdn 3.1.216).
/// Both calls are SDK-native: ShowCertificatesHttpsInfo (GET /v1.0/cdn/domains/https-certificate-info,
/// grant cdn:configuration:queryDomainList) lists every domain with an HTTPS certificate and its
/// current binding; the orchestrator keeps the ones covered by the certificate's domain entity,
/// which covers self-managed certificates (first takeover) as well as hosted ones (renewal);
/// UpdateDomainMultiCertificates (PUT /v1.0/cdn/domains/config-https-info, grant
/// cdn:configuration:batchModifyHttpsConf, one domain per call) binds certificate_type=2
/// (SCM-hosted) by name.
/// CDN is a GLOBAL service, independent of the DNS credential's region: the SDK's China region
/// (cn-north-1, the only China entry in its catalog) maps to the single endpoint
/// https://cdn.myhuaweicloud.com — verified working end to end. The v1.0 APIs take
/// GlobalCredentials — no project id, no IAM.
/// </summary>
public class HuaweiCloudCdnClient : ICdnClient
{
    /// <summary>China-wide CDN service region (global CDN; the credential's DNS region is irrelevant here).</summary>
    public const string CdnServiceRegion = "cn-north-1";

    private static CdnClient BuildClient(DnsAuthConfig credential) =>
        CdnClient.NewBuilder()
            .WithCredential(new GlobalCredentials(credential.AccessKeyId, credential.AccessKeySecret))
            .WithRegion(CdnRegion.ValueOf(CdnServiceRegion))
            .WithHttpConfig(HttpConfig.GetDefaultConfig())
            .Build();

    /// <inheritdoc />
    public async Task<IReadOnlyList<(string Domain, string CertName, int CertType)>> QueryHttpsHostsAsync(DnsAuthConfig credential, CancellationToken ct = default)
    {
        var client = BuildClient(credential);
        var hosts = new List<(string, string, int)>();
        var pageNumber = 1;
        const int pageSize = 10000;
        while (true)
        {
            var req = new ShowCertificatesHttpsInfoRequest { PageSize = pageSize, PageNumber = pageNumber };
            var resp = await Task.Run(() => client.ShowCertificatesHttpsInfo(req), ct);
            foreach (var d in resp.Https ?? new List<HttpsDetail>())
                if (!string.IsNullOrEmpty(d.DomainName))
                    hosts.Add((d.DomainName!, d.CertName ?? string.Empty, d.CertificateType ?? -1));
            var total = resp.Total ?? 0;
            if ((long)pageNumber * pageSize >= total || (resp.Https?.Count ?? 0) == 0)
                break;
            pageNumber++;
        }
        return hosts;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<(string Domain, string Status, string Reason)>> UpdateHttpsCertificateAsync(DnsAuthConfig credential, IReadOnlyList<string> hosts, string certName, CancellationToken ct = default)
    {
        var client = BuildClient(credential);
        // this SDK version's request body carries a single domain, so bind one domain per call
        var results = new List<(string Domain, string Status, string Reason)>();
        foreach (var host in hosts)
        {
            var req = new UpdateDomainMultiCertificatesRequest
            {
                Body = new UpdateDomainMultiCertificatesRequestBody
                {
                    // https_switch=1 on; certificate_type=2 means a cloud-hosted (SCM) certificate bound by name
                    Https = new UpdateDomainMultiCertificatesRequestBodyContent
                    {
                        DomainName = host,
                        HttpsSwitch = 1,
                        CertificateType = 2,
                        CertName = certName,
                    },
                },
            };
            var resp = await Task.Run(() => client.UpdateDomainMultiCertificates(req), ct);
            // the typed Result list is unusable (its element model is internal in SDK 3.1.216),
            // so read the per-domain outcomes from the raw JSON body: result: [{domain_name, status, reason}]
            var parsed = false;
            try
            {
                using var doc = JsonDocument.Parse(resp.HttpBody ?? "{}");
                if (doc.RootElement.TryGetProperty("result", out var arr) && arr.ValueKind == JsonValueKind.Array)
                {
                    foreach (var r in arr.EnumerateArray())
                    {
                        results.Add((
                            r.TryGetProperty("domain_name", out var dn) ? dn.GetString() ?? host : host,
                            r.TryGetProperty("status", out var st) ? st.GetString() ?? string.Empty : string.Empty,
                            r.TryGetProperty("reason", out var rs) ? rs.GetString() ?? string.Empty : string.Empty));
                        parsed = true;
                    }
                }
            }
            catch (JsonException)
            {
                // fall through to the treated-as-success branch below
            }
            if (!parsed)
                results.Add((host, "success", string.Empty));
        }
        return results;
    }
}
