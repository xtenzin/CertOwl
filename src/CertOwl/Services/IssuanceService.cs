using System.Security.Cryptography;
using System.Text;
using CertOwl.Models;

namespace CertOwl.Services;

/// <summary>Certificate issuance orchestration service. Protocol details live in IIssuer, DNS operations in IDnsProvider; this class only assembles parameters and writes files to disk.</summary>
public class IssuanceService
{
    private readonly ILogger<IssuanceService> _logger;
    private readonly IConfiguration _config;
    private readonly IIssuer _issuer;
    private readonly IEnumerable<IDnsProvider> _providers;

    /// <summary>Constructor.</summary>
    public IssuanceService(ILogger<IssuanceService> logger, IConfiguration config, IIssuer issuer, IEnumerable<IDnsProvider> providers)
    {
        _logger = logger;
        _config = config;
        _issuer = issuer;
        _providers = providers;
    }

    /// <summary>Issues a certificate for the domain using the DNS credential config; on success writes the cert/chain/fullchain/key PEM files to the certificate directory.</summary>
    /// <param name="domain">Domain entity.</param>
    /// <param name="dnsConfig">DNS credential config (AK/SK).</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Issuance result.</returns>
    public async Task<IssuanceResult> IssueAsync(Domain domain, DnsAuthConfig dnsConfig, CancellationToken ct = default)
    {
        var provider = _providers.FirstOrDefault(p => p.ProviderType == dnsConfig.ProviderType);
        if (provider == null)
            return new IssuanceResult(false, Rcodes.Msg(Rcodes.ProviderUnsupported, $"Unsupported DNS provider: '{dnsConfig.ProviderType}'."));

        var accountEmail = ResolveEmail(domain);

        var request = new IssueRequest(
            GetDnsNames(domain.Name, domain.Type),
            accountEmail,
            _config.GetValue("Issuance:Staging", false),
            _config["Issuance:AccountKeyPath"] ?? "/data/issuance-account.key",
            provider,
            dnsConfig,
            _config.GetValue("Issuance:DnsPropagationSeconds", 20));

        var outcome = await _issuer.IssueAsync(request, ct);
        if (!outcome.Success || outcome.FullchainPem == null || outcome.KeyPem == null)
            return new IssuanceResult(false, Rcodes.Msg(Rcodes.IssuanceFailed, outcome.Error ?? "Issuance failed."));

        var dir = GetCertDir(domain.Name);
        Directory.CreateDirectory(dir);
        var (certPem, chainPem) = SplitFullchain(outcome.FullchainPem);
        await File.WriteAllTextAsync(Path.Combine(dir, "cert.pem"), certPem, ct);
        await File.WriteAllTextAsync(Path.Combine(dir, "chain.pem"), chainPem, ct);
        await File.WriteAllTextAsync(Path.Combine(dir, "fullchain.pem"), outcome.FullchainPem, ct);
        await File.WriteAllTextAsync(Path.Combine(dir, "key.pem"), outcome.KeyPem, ct);
        _logger.LogInformation("Certificate files written to {Dir}, expiry {NotAfter}", dir, outcome.NotAfter);
        return new IssuanceResult(true, Rcodes.Msg(Rcodes.IssuanceOk, "Certificate issued successfully."));
    }

    /// <summary>Renewal simply re-runs the issuance/order flow; the native implementation depends on no external tool's account directory state.</summary>
    /// <param name="domain">Domain entity.</param>
    /// <param name="dnsConfig">DNS credential config.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Renewal result.</returns>
    public Task<IssuanceResult> RenewAsync(Domain domain, DnsAuthConfig dnsConfig, CancellationToken ct = default)
    {
        return IssueAsync(domain, dnsConfig, ct);
    }

    /// <summary>Resolves the issuance email. Prefers domain.ContactEmail; when null, empty or "-", falls back to certowl@{root domain}.</summary>
    /// <param name="domain">Domain entity.</param>
    /// <returns>Email address used for certificate issuance contact.</returns>
    public static string ResolveEmail(Domain domain)
    {
        var email = domain.ContactEmail;
        if (!string.IsNullOrWhiteSpace(email) && email != "-")
            return email.Trim();
        return "certowl@" + GetBaseDomain(domain.Name);
    }

    /// <summary>Extracts the base domain: strips the * prefix, otherwise returns the original value.</summary>
    /// <param name="domain">Domain name (may be in wildcard form).</param>
    /// <returns>The base domain.</returns>
    public static string GetBaseDomain(string domain)
    {
        if (domain.StartsWith("*."))
            return domain.Substring(2);
        return domain;
    }

    /// <summary>Expands the issuance/order domain list by domain type: single domain gives 1 entry; wildcard gives 2 (main domain + * prefix; both authorizations share one TXT record).</summary>
    /// <param name="domain">Domain name.</param>
    /// <param name="type">Single or Wildcard.</param>
    /// <returns>List of order domains.</returns>
    public static IReadOnlyList<string> GetDnsNames(string domain, string type)
    {
        var baseDomain = GetBaseDomain(domain);
        return type == "Wildcard"
            ? new[] { baseDomain, "*." + baseDomain }
            : new[] { domain };
    }

    /// <summary>Computes the TXT record name for the DNS-01 challenge.</summary>
    /// <param name="domain">Domain name (may carry the * prefix).</param>
    /// <returns>In the form _acme-challenge.example.com.</returns>
    public static string GetTxtRecordName(string domain)
    {
        return "_acme-challenge." + GetBaseDomain(domain);
    }

    /// <summary>Computes the TXT value per RFC 8555: base64url of the SHA-256 digest of keyAuthorization (= padding stripped).</summary>
    /// <param name="keyAuthz">The challenge's KeyAuthorization.</param>
    /// <returns>TXT record value.</returns>
    public static string GetTxtValue(string keyAuthz)
    {
        var hash = SHA256.HashData(Encoding.UTF8.GetBytes(keyAuthz));
        return Convert.ToBase64String(hash).TrimEnd('=').Replace('+', '-').Replace('/', '_');
    }

    /// <summary>Splits the fullchain PEM: the first certificate block is the leaf certificate, the rest is the intermediate chain.</summary>
    /// <param name="fullchain">The full chain PEM.</param>
    /// <returns>(leaf certificate PEM, chain PEM).</returns>
    public static (string CertPem, string ChainPem) SplitFullchain(string fullchain)
    {
        const string begin = "-----BEGIN CERTIFICATE-----";
        var first = fullchain.IndexOf(begin);
        if (first < 0)
            return (fullchain, string.Empty);
        var second = fullchain.IndexOf(begin, first + begin.Length);
        if (second < 0)
            return (fullchain, string.Empty);
        return (fullchain[..second].TrimEnd(), fullchain[second..].TrimEnd());
    }

    /// <summary>Output directory for certificate files (overridable via Issuance:CertDirRoot; tests use a temp directory).</summary>
    /// <param name="domain">Domain name.</param>
    /// <returns>Directory path.</returns>
    public string GetCertDir(string domain)
    {
        var root = _config["Issuance:CertDirRoot"] ?? "/data/certs";
        return Path.Combine(root, GetBaseDomain(domain));
    }
}
