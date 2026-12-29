using CertOwl.Core.Models;

namespace CertOwl.Core.Abstractions;

/// <summary>
/// Certificate hosting operations, one implementation per cloud vendor. Exists so the sync
/// orchestration can be tested without any network: the Huawei Cloud implementation signs REST
/// calls with the official SDK core (there is no official .NET SDK for SCM on NuGet).
/// </summary>
public interface IScmClient : IProviderComponent
{
    /// <summary>The DnsAuthConfig.ProviderType value this implementation serves, e.g. huaweicloud.</summary>
    string ProviderType { get; }

    /// <summary>True when this hosting service addresses endpoints by the credential's region (Huawei Cloud),
    /// so a missing region is a config error; false for global / fixed-region services.</summary>
    bool RegionRequired { get; }

    /// <summary>
    /// The region this hosting service runs in: the credential's region when <see cref="RegionRequired"/>,
    /// a fixed service region for global services (reported in the region step).
    /// </summary>
    /// <param name="credential">AK/SK + optional region.</param>
    /// <returns>The effective region reported in the region step.</returns>
    string EffectiveRegion(DnsAuthConfig credential);

    /// <summary>The vendor grant a step needs, e.g. scm:cert:list; null when the vendor has no such naming.</summary>
    /// <param name="step">Step code (e.g. <see cref="SyncCodes.StepScmList"/>).</param>
    string? ActionForStep(string step);

    /// <summary>Maps a client exception to the shared error code plus args (vendor-specific exception shapes live here).</summary>
    /// <param name="e">Exception thrown by this client's calls.</param>
    /// <param name="region">Effective service region (used for network hints).</param>
    /// <param name="step">Step code the failure happened in, for the grant hint.</param>
    (string Code, Dictionary<string, string> Args) DescribeError(Exception e, string? region, string? step);

    /// <summary>Lists hosted certificates; returns (id, name) pairs.</summary>
    /// <param name="credential">AK/SK + region.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<IReadOnlyList<(string Id, string Name)>> ListAsync(DnsAuthConfig credential, CancellationToken ct = default);

    /// <summary>Imports a certificate into hosting and returns the new certificate id.</summary>
    /// <param name="credential">AK/SK + region.</param>
    /// <param name="name">Hosting certificate name.</param>
    /// <param name="certPem">Leaf certificate PEM.</param>
    /// <param name="keyPem">Private key PEM.</param>
    /// <param name="chainPem">Intermediate chain PEM (may be empty).</param>
    /// <param name="ct">Cancellation token.</param>
    Task<string> ImportAsync(DnsAuthConfig credential, string name, string certPem, string keyPem, string chainPem, CancellationToken ct = default);

    /// <summary>Deletes a hosted certificate by id.</summary>
    /// <param name="credential">AK/SK + region.</param>
    /// <param name="id">Certificate id.</param>
    /// <param name="ct">Cancellation token.</param>
    Task DeleteAsync(DnsAuthConfig credential, string id, CancellationToken ct = default);
}
