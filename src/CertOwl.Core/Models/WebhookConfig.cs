using System;

namespace CertOwl.Core.Models;

/// <summary>Webhook push configuration. One row is one outbound HTTP address with its
/// subscribed event types and optional signing secret (P2-03 TB01-007).</summary>
public class WebhookConfig
{
    /// <summary>Primary key, auto-increment integer.</summary>
    public virtual int Id { get; set; }

    /// <summary>Config name, user-defined, used to tell multiple webhook addresses apart (rule 43).</summary>
    public virtual string Name { get; set; } = string.Empty;

    /// <summary>The webhook address (HTTP/HTTPS URL).</summary>
    public virtual string Url { get; set; } = string.Empty;

    /// <summary>Subscribed event types as a JSON array of wire names; empty string means all events (rule 43).</summary>
    public virtual string Events { get; set; } = string.Empty;

    /// <summary>HMAC-SHA256 signing secret in the encrypted <c>v1.</c> storage form; empty string means unsigned (rule 44).</summary>
    public virtual string Secret { get; set; } = string.Empty;

    /// <summary>Enable/disable switch; disabled configs take no part in pushing (rule 43).</summary>
    public virtual bool Enabled { get; set; } = true;

    /// <summary>Creation time (UTC).</summary>
    public virtual DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Update time (UTC).</summary>
    public virtual DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
