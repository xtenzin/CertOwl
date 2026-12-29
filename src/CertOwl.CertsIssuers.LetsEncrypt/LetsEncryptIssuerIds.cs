namespace CertOwl.CertsIssuers.LetsEncrypt;

/// <summary>
/// Provider strings of the two Let's Encrypt issuer implementations. The strings are the
/// identifiers a domain carries as its issuer choice (rule 39); the main project and the UI
/// only ever handle them as opaque strings.
/// </summary>
public static class LetsEncryptIssuerIds
{
    /// <summary>The production Let's Encrypt directory; the default choice for new domains.</summary>
    public const string Production = "letsencrypt-prod";

    /// <summary>The staging (testing) Let's Encrypt directory; does not consume production rate limits.</summary>
    public const string Test = "letsencrypt-test";
}
