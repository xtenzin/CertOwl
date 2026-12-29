using System;

namespace CertOwl.Core.Models;

/// <summary>DDNS record. Binds one full domain name to one public IP source (P2-03 TB01-006).</summary>
public class DdnsRecord
{
    /// <summary>Primary key, auto-increment integer.</summary>
    public virtual int Id { get; set; }

    /// <summary>Full domain name: at least two levels, subdomains allowed, wildcards not allowed; unique.</summary>
    public virtual string Domain { get; set; } = string.Empty;

    /// <summary>Foreign key → DnsAuthConfig.Id; the DNS identity used to update the cloud record.</summary>
    public virtual int DnsAuthConfigId { get; set; }

    /// <summary>Foreign key → PublicIpSource.Id; where the current public IP comes from.</summary>
    public virtual int IpSourceId { get; set; }

    /// <summary>Update interval in seconds; default 600, lower bound 10 (rule 23).</summary>
    public virtual int UpdateIntervalSeconds { get; set; } = 600;

    /// <summary>Enable/disable switch; disabled records take no part in automatic updates (rule 31).</summary>
    public virtual bool Enabled { get; set; } = true;

    /// <summary>Optional free-text description; synced to the cloud record where the provider
    /// supports it (rule 33), truncated per provider cap; null or empty means unset.</summary>
    public virtual string? Description { get; set; }

    /// <summary>Current resolved IP, doubling as the local comparison cache; empty means never updated (rule 23).</summary>
    public virtual string CurrentIp { get; set; } = string.Empty;

    /// <summary>Last update time; null means never updated.</summary>
    public virtual DateTime? LastUpdatedAt { get; set; }

    /// <summary>Last scheduled-check time (UTC), moved on every automatic run including the
    /// skipped ones (rule 36); null means the record was never scheduled-checked.</summary>
    public virtual DateTime? LastRunAt { get; set; }

    /// <summary>Last result: SUCCESS or FAILED; empty means never updated.</summary>
    public virtual string LastResult { get; set; } = string.Empty;

    /// <summary>Last failure reason; empty means no failure.</summary>
    public virtual string LastErrorMessage { get; set; } = string.Empty;

    /// <summary>Creation time (UTC).</summary>
    public virtual DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Update time (UTC).</summary>
    public virtual DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>The associated DNS credential config.</summary>
    public virtual DnsAuthConfig DnsAuthConfig { get; set; } = null!;

    /// <summary>The associated public IP source.</summary>
    public virtual PublicIpSource IpSource { get; set; } = null!;
}
