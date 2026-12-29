using CertOwl.Core.Models;

namespace CertOwl.Core.Abstractions;

/// <summary>
/// CDN operations needed to bind a hosted certificate to accelerated domains, one implementation
/// per cloud vendor. Abstracted so the update orchestration is testable without network.
/// </summary>
public interface ICdnClient : IProviderComponent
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
