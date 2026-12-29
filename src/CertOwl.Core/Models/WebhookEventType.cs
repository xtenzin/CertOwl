using System.Text.Json.Serialization;

namespace CertOwl.Core.Models;

/// <summary>Webhook event types (ML03-007); wire names follow the P2-04 enum table.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum WebhookEventType
{
    /// <summary>Certificate is expiring soon (triggered at one of the configured pre-expiry tiers, rule 43).</summary>
    [JsonStringEnumMemberName("CERT_EXPIRING")]
    CertExpiring,

    /// <summary>A certificate was issued successfully.</summary>
    [JsonStringEnumMemberName("CERT_ISSUED")]
    CertIssued,

    /// <summary>Certificate issuance failed.</summary>
    [JsonStringEnumMemberName("CERT_ISSUE_FAILED")]
    CertIssueFailed,

    /// <summary>A certificate was renewed successfully.</summary>
    [JsonStringEnumMemberName("CERT_RENEWED")]
    CertRenewed,

    /// <summary>Certificate renewal failed.</summary>
    [JsonStringEnumMemberName("CERT_RENEW_FAILED")]
    CertRenewFailed,

    /// <summary>A DDNS record was updated in the cloud successfully.</summary>
    [JsonStringEnumMemberName("DDNS_UPDATED")]
    DdnsUpdated,

    /// <summary>A DDNS update run failed.</summary>
    [JsonStringEnumMemberName("DDNS_UPDATE_FAILED")]
    DdnsUpdateFailed,

    /// <summary>An IP source failed its real fetches consecutively (rule 43, CI15-006).</summary>
    [JsonStringEnumMemberName("IP_SOURCE_FETCH_FAILED")]
    IpSourceFetchFailed
}
