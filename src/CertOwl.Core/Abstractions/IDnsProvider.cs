using CertOwl.Core.Models;

namespace CertOwl.Core.Abstractions;

/// <summary>Abstraction for DNS TXT challenge record operations, one implementation per cloud vendor (N1 defines only the interface and a fake implementation; real implementations come in N1b).</summary>
public interface IDnsProvider : IProviderComponent
{
    /// <summary>The DnsAuthConfig.ProviderType value this implementation corresponds to, e.g. huaweicloud, aliyun.</summary>
    string ProviderType { get; }

    /// <summary>
    /// Adds a validation record (or merges it into an existing TXT record of the same name).
    /// domain is the certificate's main domain (without the * prefix); recordName is the full record name, e.g. _acme-challenge.example.com.
    /// One recordName may carry multiple values (single-domain + wildcard authorizations); implementations must support coexisting values under the same name.
    /// </summary>
    Task AddTxtAsync(string domain, string recordName, string value, DnsAuthConfig credential, CancellationToken ct = default);

    /// <summary>Removes the value added by this call; when it is the only value left in the same-name record set, delete the whole record. Failures are logged by the caller—do not silently swallow them.</summary>
    Task RemoveTxtAsync(string domain, string recordName, string value, DnsAuthConfig credential, CancellationToken ct = default);

    /// <summary>
    /// Tests the DNS credential config: verifies only that the AK/SK identity and region are valid, not DNS operation permissions.
    /// Providers authenticate differently; the implementation decides which API to call and how to read errors; never throws—failures go into the report.
    /// </summary>
    Task<DnsCheckReport> CheckCredentialAsync(DnsAuthConfig credential, CancellationToken ct = default);

    /// <summary>
    /// Tests DNS operation permissions for a domain: locate the zone by root domain, read the record list, add a test TXT record, confirm it, then delete it.
    /// domain is the certificate's main domain (without the * prefix). Each step's result, and any authorization likely missing on failure, goes into the report; never throws.
    /// </summary>
    Task<DnsCheckReport> CheckDomainAsync(string domain, DnsAuthConfig credential, CancellationToken ct = default);
}
