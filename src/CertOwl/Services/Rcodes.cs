namespace CertOwl.Services;

/// <summary>
/// Stable business response codes carried as the <c>[RCODE:code]</c> prefix of API
/// <c>message</c> values (see docs/en-US/P1-08-api-common-responses.md). The registry of
/// meaning, trigger conditions, data args and localized wording lives in the project's
/// P2-05 API document; a published code must never change meaning or be reused.
/// The UI translates known codes; unknown codes fall back to the raw English text.
/// </summary>
public static class Rcodes
{
    /// <summary>401: the API key is missing or invalid.</summary>
    public const string AuthFailed = "AUTH_FAILED";

    /// <summary>404: the activity log entity does not exist.</summary>
    public const string LogNotFound = "LOG_NOT_FOUND";

    /// <summary>404: the certificate entity does not exist.</summary>
    public const string CertNotFound = "CERT_NOT_FOUND";

    /// <summary>404: the DNS auth config entity does not exist.</summary>
    public const string ConfigNotFound = "CONFIG_NOT_FOUND";

    /// <summary>404: the domain entity does not exist.</summary>
    public const string DomainNotFound = "DOMAIN_NOT_FOUND";

    /// <summary>400: a required request field is empty; the field name is in <c>data.field</c>.</summary>
    public const string FieldRequired = "FIELD_REQUIRED";

    /// <summary>400: the request body is absent or cannot be deserialized as JSON.</summary>
    public const string BodyMalformed = "BODY_MALFORMED";

    /// <summary>400: region is missing while the provider is huaweicloud; <c>data.field</c> is region.</summary>
    public const string RegionRequiredHuawei = "REGION_REQUIRED_HUAWEI";

    /// <summary>400: the referenced DNS auth config does not exist; <c>data.field</c> is dnsAuthConfigId.</summary>
    public const string DnsConfigNotFound = "DNS_CONFIG_NOT_FOUND";

    /// <summary>Issuance/renew result: the config's provider has no implementation; the provider key is single-quoted in the message.</summary>
    public const string ProviderUnsupported = "PROVIDER_UNSUPPORTED";

    /// <summary>Issuance/renew result: the ACME flow failed; the raw provider error follows the prefix.</summary>
    public const string IssuanceFailed = "ISSUANCE_FAILED";

    /// <summary>Issuance/renew result: the certificate issued successfully; the raw success note follows the prefix.</summary>
    public const string IssuanceOk = "ISSUANCE_OK";

    /// <summary>500: unhandled server exception; the raw exception message follows the prefix.</summary>
    public const string InternalError = "INTERNAL_ERROR";

    /// <summary>Builds the message value in the P1-08 form: <c>[RCODE:&lt;code&gt;] &lt;text&gt;</c>.</summary>
    /// <param name="code">One of the constants above.</param>
    /// <param name="text">English hint text for humans; not a machine interface.</param>
    /// <returns>The prefixed message.</returns>
    public static string Msg(string code, string text) => $"[RCODE:{code}] {text}";
}
