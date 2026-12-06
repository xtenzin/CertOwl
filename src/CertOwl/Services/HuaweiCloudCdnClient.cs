using CertOwl.Models;
using HuaweiCloud.SDK.Cdn.V1;
using HuaweiCloud.SDK.Cdn.V1.Model;
using HuaweiCloud.SDK.Core;
using HuaweiCloud.SDK.Core.Auth;
using CdnClientV2 = HuaweiCloud.SDK.Cdn.V2.CdnClient;
using CdnV2 = HuaweiCloud.SDK.Cdn.V2.Model;

namespace CertOwl.Services;

/// <summary>
/// CDN operations needed to bind a hosted certificate to accelerated domains, one implementation
/// per cloud vendor. Abstracted so the update orchestration is testable without network.
/// </summary>
public interface ICdnClient
{
    /// <summary>The DnsAuthConfig.ProviderType value this implementation serves, e.g. huaweicloud.</summary>
    string ProviderType { get; }

    /// <summary>
    /// True when binding a domain's HTTPS references a certificate in cloud hosting (Huawei Cloud:
    /// cert_name + scm_certificate_id, CDN.0001 without the id). False when the binding carries the
    /// PEM itself (the vendor's CDN has its own certificate store) — then the orchestration does not
    /// require the hosting sync to run first.
    /// </summary>
    bool RequiresHostingCertificate { get; }

    /// <summary>The vendor grant a step needs, e.g. cdn:configuration:queryDomainList; null when the vendor has no such naming.</summary>
    /// <param name="step">Step code (e.g. <see cref="SyncCodes.StepCdnMatch"/>).</param>
    string? ActionForStep(string step);

    /// <summary>Maps a client exception to the shared error code plus args (vendor-specific exception shapes live here).</summary>
    /// <param name="e">Exception thrown by this client's calls.</param>
    /// <param name="step">Step code the failure happened in, for the grant hint.</param>
    (string Code, Dictionary<string, string> Args) DescribeError(Exception e, string? step);

    /// <summary>
    /// Lists every CDN accelerated domain — not only the HTTPS-enabled ones — with its run
    /// status (running / configuring / stopped / ...) and HTTPS switch (0 off, 1 on, 2 being
    /// configured, 3 configure failed, 4 being disabled, 5 disable failed). The caller picks
    /// the ones covered by a certificate's domain entity: domains with HTTPS off are enabled
    /// and bound by the update call, so a CDN domain never needs the console switch first.
    /// </summary>
    /// <param name="credential">AK/SK + region.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<IReadOnlyList<(string Domain, string Status, int HttpsSwitch)>> QueryDomainsAsync(DnsAuthConfig credential, CancellationToken ct = default);

    /// <summary>Binds the certificate to the given domains' HTTPS configuration; returns per-domain (domain, status, reason).</summary>
    /// <param name="credential">AK/SK + region.</param>
    /// <param name="hosts">Accelerated domain names.</param>
    /// <param name="binding">What to bind: hosting reference and/or PEM, per <see cref="RequiresHostingCertificate"/>.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<IReadOnlyList<(string Domain, string Status, string Reason)>> UpdateHttpsCertificateAsync(DnsAuthConfig credential, IReadOnlyList<string> hosts, CdnBinding binding, CancellationToken ct = default);
}

/// <summary>
/// One CDN HTTPS binding: the stable certificate name CertOwl uses at the vendor, the hosting
/// certificate id (empty when the CDN binds PEM directly), and the PEM contents for vendors whose
/// CDN stores the certificate itself. Each client reads what its vendor needs.
/// </summary>
/// <param name="CertName">Stable certificate name (certowl-example.com / certowl-wildcard-example.com).</param>
/// <param name="HostingCertId">Hosting certificate id from a completed hosting sync; empty when not required.</param>
/// <param name="FullchainPem">Fullchain PEM (leaf first).</param>
/// <param name="KeyPem">Private key PEM.</param>
public sealed record CdnBinding(string CertName, string HostingCertId, string FullchainPem, string KeyPem);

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
public class HuaweiCloudCdnClient : ICdnClient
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
