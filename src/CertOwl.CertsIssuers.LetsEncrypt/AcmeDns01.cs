using System.Security.Cryptography;
using System.Text;
using CertOwl.Core;

namespace CertOwl.CertsIssuers.LetsEncrypt;

/// <summary>
/// DNS-01 challenge helpers per RFC 8555. Protocol-level details stay inside the issuer
/// library (R21); the orchestration layer only knows the IIssuer abstraction.
/// </summary>
internal static class AcmeDns01
{
    /// <summary>Computes the TXT record name for the DNS-01 challenge.</summary>
    /// <param name="domain">Domain name (may carry the * prefix).</param>
    /// <returns>In the form _acme-challenge.example.com.</returns>
    public static string GetTxtRecordName(string domain)
    {
        return "_acme-challenge." + DomainNames.GetBaseDomain(domain);
    }

    /// <summary>Computes the TXT value per RFC 8555: base64url of the SHA-256 digest of keyAuthorization (= padding stripped).</summary>
    /// <param name="keyAuthz">The challenge's KeyAuthorization.</param>
    /// <returns>TXT record value.</returns>
    public static string GetTxtValue(string keyAuthz)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(keyAuthz));
        return Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }
}
