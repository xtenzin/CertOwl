namespace CertOwl.Core.Models;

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
