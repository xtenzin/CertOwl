namespace CertOwl.Core.Models;

/// <summary>
/// Business codes carried by certificate sync reports (to cloud hosting / CDN). Steps reuse
/// <see cref="DnsCheckStep"/>/<see cref="DnsCheckStatus"/> and the shared STEP.REGION /
/// STEP.PROVIDER / STEP.DNS_CONFIG codes; failure args reuse the ERR.* kinds and are rendered
/// by the same UI message table. Codes are a public contract.
/// </summary>
public static class SyncCodes
{
    // Reports (DnsCheckReport.Code)
    public const string SyncHosting = "SYNC.HOSTING";
    public const string SyncCdn = "SYNC.CDN";

    // Sync-specific steps (DnsCheckStep.Code)
    public const string StepCertData = "STEP.CERT_DATA";
    public const string StepScmList = "STEP.SCM_LIST";
    public const string StepScmImport = "STEP.SCM_IMPORT";
    public const string StepScmDeleteOld = "STEP.SCM_DELETE_OLD";
    public const string StepCdnMatch = "STEP.CDN_MATCH";
    public const string StepCdnHttps = "STEP.CDN_HTTPS";

    /// <summary>SCM certificate name for a domain: certowl-example.com, wildcard as certowl-wildcard-example.com.</summary>
    /// <param name="domainName">Domain name (may be *.example.com).</param>
    /// <returns>Hosting certificate name, stable across syncs of the same domain.</returns>
    public static string ScmCertName(string domainName)
    {
        var baseName = CertOwl.Core.DomainNames.GetBaseDomain(domainName.Trim());
        return domainName.Trim().StartsWith("*.", System.StringComparison.OrdinalIgnoreCase)
            ? $"certowl-wildcard-{baseName}"
            : $"certowl-{baseName}";
    }
}
