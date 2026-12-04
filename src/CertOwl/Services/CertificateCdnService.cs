using CertOwl.Models;
using Microsoft.Extensions.Logging;

namespace CertOwl.Services;

/// <summary>
/// Updates the HTTPS certificate of CDN accelerated domains for one issued certificate.
/// Flow: ensure the certificate is in hosting (full hosting sync first — CDN binds hosted
/// certificates by name), then list ALL CDN accelerated domains and keep the running ones
/// covered by the domain entity (wildcard scope is exact: a wildcard cert covers the apex
/// and single-level subdomains only), then bind the hosted certificate — a single update
/// call enables HTTPS where it was off, takes over self-managed certificates (the
/// first-time case) and renews hosted ones. Discovering via HTTPS-only APIs would miss
/// domains with the switch off, so it is not used.
/// Nothing to bind is a reportable outcome, not an error to hide: reason no-cdn-domain when
/// no accelerated domain falls under the coverage, not-running when covered domains exist
/// but none are in running state.
/// </summary>
public class CertificateCdnService
{
    private readonly CertificateSyncService _sync;
    private readonly ICdnClient _cdn;
    private readonly ILogger<CertificateCdnService> _logger;

    /// <summary>Constructor.</summary>
    /// <param name="sync">Hosting sync service (CDN binds hosted certificates by name).</param>
    /// <param name="cdn">CDN client.</param>
    /// <param name="logger">Logger.</param>
    public CertificateCdnService(CertificateSyncService sync, ICdnClient cdn, ILogger<CertificateCdnService> logger)
    {
        _sync = sync;
        _cdn = cdn;
        _logger = logger;
    }

    /// <summary>Runs the CDN HTTPS update for one certificate.</summary>
    /// <param name="cert">Certificate entity (PEM contents loaded).</param>
    /// <param name="domain">Domain entity with DnsAuthConfig loaded.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Step report; report code <see cref="SyncCodes.SyncCdn"/>.</returns>
    public async Task<DnsCheckReport> UpdateCdnAsync(Certificate cert, Domain domain, CancellationToken ct = default)
    {
        var certName = SyncCodes.ScmCertName(domain.Name);
        var args = new Dictionary<string, string>
        {
            ["domain"] = domain.Name,
            ["certName"] = certName,
            ["certId"] = cert.Id.ToString(),
        };
        var steps = new List<DnsCheckStep>();

        // 1-6. hosting must succeed first: CDN binds hosted certificates by name, and the binding
        // call also requires the SCM certificate id (CDN.0001 without it, live-verified) — the
        // import step of a successful sync always reports it as newId
        var hosting = await _sync.SyncToHostingAsync(cert, domain, ct);
        steps.AddRange(hosting.Steps);
        if (!hosting.Success)
        {
            steps.Add(new DnsCheckStep(SyncCodes.StepCdnMatch, DnsCheckStatus.Skipped));
            steps.Add(new DnsCheckStep(SyncCodes.StepCdnHttps, DnsCheckStatus.Skipped));
            return new DnsCheckReport(SyncCodes.SyncCdn, steps, args);
        }
        var scmCertId = hosting.Steps
            .FirstOrDefault(s => s.Code == SyncCodes.StepScmImport && s.Status == DnsCheckStatus.Passed)?
            .Args is { } importArgs && importArgs.TryGetValue("newId", out var nid) ? nid : string.Empty;

        // 7. which running CDN accelerated domains fall under this certificate's domain coverage —
        // discovery uses the full domain list so HTTPS-off domains are found too (the update call
        // enables HTTPS and binds the hosted certificate in one shot)
        IReadOnlyList<string> matched;
        try
        {
            var raw = await _cdn.QueryDomainsAsync(domain.DnsAuthConfig!, ct);
            var covered = raw.Where(h => HostCoveredBy(domain.Name, h.Domain)).ToList();
            var matchArgs = new Dictionary<string, string> { ["certName"] = certName, ["domain"] = domain.Name, ["total"] = raw.Count.ToString() };
            if (covered.Count == 0)
            {
                matchArgs["reason"] = "no-cdn-domain";
                matchArgs["cdnHosts"] = string.Join(", ", raw.Take(5).Select(h => $"{h.Domain}({h.Status})")) + (raw.Count > 5 ? $" … ({raw.Count})" : string.Empty);
                steps.Add(new DnsCheckStep(SyncCodes.StepCdnMatch, DnsCheckStatus.Failed, matchArgs));
                steps.Add(new DnsCheckStep(SyncCodes.StepCdnHttps, DnsCheckStatus.Skipped));
                return new DnsCheckReport(SyncCodes.SyncCdn, steps, args);
            }
            // bindable = the domain serves traffic: v1.0 reports running domains as online
            // (live-verified), running appears in other CDN APIs; configuring/offline/etc are not
            var running = covered.Where(h => IsServingStatus(h.Status)).ToList();
            if (running.Count == 0)
            {
                matchArgs["reason"] = "not-running";
                matchArgs["cdnHosts"] = string.Join(", ", covered.Select(h => $"{h.Domain}({h.Status})"));
                steps.Add(new DnsCheckStep(SyncCodes.StepCdnMatch, DnsCheckStatus.Failed, matchArgs));
                steps.Add(new DnsCheckStep(SyncCodes.StepCdnHttps, DnsCheckStatus.Skipped));
                return new DnsCheckReport(SyncCodes.SyncCdn, steps, args);
            }
            // binding uses the plain host names; the report marks HTTPS-off hosts with *
            matched = running.Select(h => h.Domain).ToList();
            matchArgs["matched"] = matched.Count.ToString();
            matchArgs["hosts"] = string.Join(", ", running.Select(h => h.Domain + (h.HttpsSwitch == 1 ? string.Empty : "*")));
            steps.Add(new DnsCheckStep(SyncCodes.StepCdnMatch, DnsCheckStatus.Passed, matchArgs));
        }
        catch (Exception e)
        {
            var (_, errArgs) = HuaweiCloudDnsProvider.DescribeError(e, HuaweiCloudCdnClient.CdnServiceRegion, "cdn:configuration:queryDomainList", "cdn.myhuaweicloud.com");
            steps.Add(new DnsCheckStep(SyncCodes.StepCdnMatch, DnsCheckStatus.Failed, errArgs));
            steps.Add(new DnsCheckStep(SyncCodes.StepCdnHttps, DnsCheckStatus.Skipped));
            return new DnsCheckReport(SyncCodes.SyncCdn, steps, args);
        }

        // 8. bind the hosted certificate to the matched domains
        try
        {
            var results = await _cdn.UpdateHttpsCertificateAsync(domain.DnsAuthConfig!, matched, certName, scmCertId, ct);
            var failures = results.Where(r => !string.Equals(r.Status, "success", StringComparison.OrdinalIgnoreCase)).ToList();
            if (failures.Count == 0)
            {
                steps.Add(new DnsCheckStep(SyncCodes.StepCdnHttps, DnsCheckStatus.Passed, new Dictionary<string, string>
                {
                    ["count"] = matched.Count.ToString(),
                    ["hosts"] = string.Join(", ", matched),
                }));
                _logger.LogInformation("CDN HTTPS certificate updated for {Count} domain(s) of {Domain}", matched.Count, domain.Name);
            }
            else
            {
                var failArgs = new Dictionary<string, string>
                {
                    ["failed"] = string.Join("; ", failures.Select(f => $"{f.Domain}: {(string.IsNullOrWhiteSpace(f.Reason) ? f.Status : f.Reason)}")),
                    ["certName"] = certName,
                };
                steps.Add(new DnsCheckStep(SyncCodes.StepCdnHttps, DnsCheckStatus.Failed, failArgs));
            }
        }
        catch (Exception e)
        {
            var (_, errArgs) = HuaweiCloudDnsProvider.DescribeError(e, HuaweiCloudCdnClient.CdnServiceRegion, "cdn:configuration:batchModifyHttpsConf", "cdn.myhuaweicloud.com");
            steps.Add(new DnsCheckStep(SyncCodes.StepCdnHttps, DnsCheckStatus.Failed, errArgs));
        }
        return new DnsCheckReport(SyncCodes.SyncCdn, steps, args);
    }

    /// <summary>
    /// True when a CDN domain in this status serves traffic and can carry a certificate.
    /// Observed live: ListDomains reports serving domains as online; running is the spelling
    /// used by other CDN status APIs. configuring/offline/deleted and friends are not bindable.
    /// </summary>
    /// <param name="status">CDN domain status string.</param>
    /// <returns>True when the domain accepts HTTPS configuration.</returns>
    public static bool IsServingStatus(string status) =>
        string.Equals(status, "online", StringComparison.OrdinalIgnoreCase) ||
        string.Equals(status, "running", StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// True when the CDN host is covered by the domain entity's certificate. Exact for single
    /// domains; a wildcard covers the apex (the cert SAN includes it) and single-level
    /// subdomains only — a.b.example.com is NOT covered by *.example.com.
    /// </summary>
    /// <param name="domainName">Domain entity name (example.com or *.example.com).</param>
    /// <param name="host">CDN accelerated domain name.</param>
    /// <returns>True when this certificate belongs on that CDN host.</returns>
    public static bool HostCoveredBy(string domainName, string host)
    {
        var d = domainName.Trim().ToLowerInvariant();
        var h = host.Trim().TrimEnd('.').ToLowerInvariant();
        if (h.Length == 0 || h.Contains('*'))
            return false; // CDN accelerated domains are concrete hosts, never wildcard patterns
        if (d.StartsWith("*."))
        {
            var baseDomain = d[2..];
            if (h == baseDomain)
                return true;
            return h.EndsWith("." + baseDomain) && !h[..(h.Length - baseDomain.Length - 1)].Contains('.');
        }
        return h == d;
    }
}
