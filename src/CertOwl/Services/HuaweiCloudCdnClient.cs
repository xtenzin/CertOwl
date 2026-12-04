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
    /// <summary>Lists CDN accelerated domains currently bound to a hosted certificate name.</summary>
    /// <param name="credential">AK/SK + region.</param>
    /// <param name="certName">Hosting certificate name.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<IReadOnlyList<string>> QueryMatchedHostsAsync(DnsAuthConfig credential, string certName, CancellationToken ct = default);

    /// <summary>Binds the hosted certificate to the given domains' HTTPS configuration; returns per-domain (domain, status, reason).</summary>
    /// <param name="credential">AK/SK + region.</param>
    /// <param name="hosts">Accelerated domain names.</param>
    /// <param name="certName">Hosting certificate name.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<IReadOnlyList<(string Domain, string Status, string Reason)>> UpdateHttpsCertificateAsync(DnsAuthConfig credential, IReadOnlyList<string> hosts, string certName, CancellationToken ct = default);
}

/// <summary>
/// Huawei Cloud CDN client. The SDK (HuaweiCloud.SDK.Cdn 3.1.216) covers the HTTPS certificate
/// update (UpdateDomainMultiCertificates, certificate_type=2 binds a hosted certificate by name,
/// one domain per call), but the matched-hosts query is not in this SDK version, so it goes over
/// signed REST with the X-Project-Id header (CDN v1 is project-scoped via that header, not the URL).
/// CDN is a GLOBAL service: its API lives at cdn.cn-north-1 with that region's project id,
/// independent of the DNS credential's region (the SDK's own region catalog confirms China =
/// cn-north-1 only; cdn.myhuaweicloud.com is a content edge, not the API gateway).
/// </summary>
public class HuaweiCloudCdnClient : ICdnClient
{
    /// <summary>China-wide CDN service region (global CDN; the credential's DNS region is irrelevant here).</summary>
    public const string CdnServiceRegion = "cn-north-1";

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    /// <inheritdoc />
    public async Task<IReadOnlyList<string>> QueryMatchedHostsAsync(DnsAuthConfig credential, string certName, CancellationToken ct = default)
    {
        var url = $"https://cdn.{CdnServiceRegion}.myhuaweicloud.com/v1/cdn/certificates/matched-hosts?certificate_name={Uri.EscapeDataString(certName)}";
        var request = new HuaweiCloud.SDK.Core.HttpRequest(
            "GET", "application/json", new Uri(url),
            new System.Net.WebHeaderCollection { { "X-Project-Id", HuaweiCloudScmClient.ResolveProjectId(credential, CdnServiceRegion) } },
            null, null, SigningAlgorithm.HmacSha256, true);
        var basic = new BasicCredentials(credential.AccessKeyId, credential.AccessKeySecret);
        Signer.GetInstance().Sign(request, basic);
        using var message = request.ToHttpRequestMessage();
        using var response = await Http.SendAsync(message, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw MapStatus(response, body);
        using var doc = JsonDocument.Parse(body);
        if (!doc.RootElement.TryGetProperty("hosts", out var hosts))
            return Array.Empty<string>();
        return hosts.EnumerateArray().Select(h => h.GetString() ?? string.Empty).Where(s => s.Length > 0).ToList();
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<(string Domain, string Status, string Reason)>> UpdateHttpsCertificateAsync(DnsAuthConfig credential, IReadOnlyList<string> hosts, string certName, CancellationToken ct = default)
    {
        var client = CdnClient.NewBuilder()
            .WithCredential(new BasicCredentials(credential.AccessKeyId, credential.AccessKeySecret))
            .WithRegion(CdnRegion.ValueOf(CdnServiceRegion))
            .WithHttpConfig(HttpConfig.GetDefaultConfig())
            .Build();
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

    private static ServiceResponseException MapStatus(HttpResponseMessage response, string body)
    {
        string code = string.Empty, msg = body;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error_code", out var ec))
                code = ec.GetString() ?? string.Empty;
            if (doc.RootElement.TryGetProperty("error_msg", out var em))
                msg = em.GetString() ?? body;
        }
        catch (JsonException)
        {
            // non-JSON error body: keep the raw text
        }
        return new ServiceResponseException((int)response.StatusCode, new SdkError { ErrorCode = code, ErrorMsg = msg });
    }
}
