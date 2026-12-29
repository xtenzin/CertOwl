using CertOwl.Core.Models;

namespace CertOwl.Core.Abstractions;

/// <summary>Certificate issuance abstraction. The real implementation is Certes-based (CertesIssuer); tests inject a fake implementation.</summary>
public interface IIssuer
{
    /// <summary>Completes one issuance via the DNS-01 challenge; returns only PEM content and writes no files to disk (file writing is IssuanceService's job).</summary>
    /// <param name="request">Issuance request.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<IssueOutcome> IssueAsync(IssueRequest request, CancellationToken ct = default);
}
