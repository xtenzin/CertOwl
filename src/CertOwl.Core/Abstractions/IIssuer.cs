using CertOwl.Core.Models;

namespace CertOwl.Core.Abstractions;

/// <summary>Certificate issuance abstraction. Issuer implementations live in their own libraries (e.g. CertOwl.CertsIssuers.LetsEncrypt);
/// tests inject a fake implementation. Issuers are provider-bound, so the platform registry resolves them by provider string.</summary>
public interface IIssuer : IProviderComponent
{
    /// <summary>Completes one issuance via the DNS-01 challenge; returns only PEM content and writes no files to disk (file writing is IssuanceService's job).</summary>
    /// <param name="request">Issuance request.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<IssueOutcome> IssueAsync(IssueRequest request, CancellationToken ct = default);
}
