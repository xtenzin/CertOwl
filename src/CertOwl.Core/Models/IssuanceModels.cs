using CertOwl.Core.Abstractions;

namespace CertOwl.Core.Models;

/// <summary>All inputs for one certificate issuance request.</summary>
/// <param name="DnsNames">Domains the certificate covers: 1 entry for a single domain, 2 for a wildcard (main domain plus the * prefix).</param>
/// <param name="ContactEmail">Contact email for certificate issuance.</param>
/// <param name="UseStagingCa">true to use the Let's Encrypt staging directory (testing does not consume production limits).</param>
/// <param name="AccountKeyPath">Persistence path of the account key PEM; must live inside the /data volume.</param>
/// <param name="DnsProvider">DNS provider that performs the TXT challenge.</param>
/// <param name="DnsCredential">DNS access credentials (AK/SK, Region).</param>
/// <param name="DnsPropagationSeconds">Seconds to wait after writing the TXT record and before submitting validation.</param>
public sealed record IssueRequest(
    IReadOnlyList<string> DnsNames,
    string ContactEmail,
    bool UseStagingCa,
    string AccountKeyPath,
    IDnsProvider DnsProvider,
    DnsAuthConfig DnsCredential,
    int DnsPropagationSeconds);

/// <summary>Outcome of one issuance. On success FullchainPem/KeyPem are set; on failure Error is set.</summary>
public sealed record IssueOutcome(
    bool Success,
    string? Error,
    string? FullchainPem = null,
    string? KeyPem = null,
    DateTime? NotAfter = null);

/// <summary>Unified outward-facing result of issuance/renewal; controllers depend on this type.</summary>
public record IssuanceResult(bool Success, string Message);
