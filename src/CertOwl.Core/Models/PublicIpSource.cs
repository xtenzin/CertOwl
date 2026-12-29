using System;

namespace CertOwl.Core.Models;

/// <summary>Public IP source. One row is one "show my IP" service fetch configuration (P2-03 TB01-005).</summary>
public class PublicIpSource
{
    /// <summary>Primary key, auto-increment integer.</summary>
    public virtual int Id { get; set; }

    /// <summary>Config name, user-defined, used to tell multiple IP sources apart.</summary>
    public virtual string Name { get; set; } = string.Empty;

    /// <summary>Fetch provider type; only url is shipped initially.</summary>
    public virtual string Provider { get; set; } = string.Empty;

    /// <summary>Built-in parse rule: plain_ip (the body is the IP itself) or smart_extract (extract the first valid IP from text).</summary>
    public virtual string ParseRule { get; set; } = string.Empty;

    /// <summary>URL of the show-IP service.</summary>
    public virtual string Url { get; set; } = string.Empty;

    /// <summary>Supported address family: ipv4 or ipv6; one family per source.</summary>
    public virtual string AddressFamily { get; set; } = string.Empty;

    /// <summary>Time of the last real fetch (UTC); null means the source has never been fetched (rule 38).</summary>
    public virtual DateTime? LastFetchedAt { get; set; }

    /// <summary>Latest successfully parsed IP; null means no successful fetch yet (rule 38).</summary>
    public virtual string? LastIp { get; set; }

    /// <summary>Reason of the last failed fetch; null means the last fetch succeeded or the source was never fetched (rule 38).</summary>
    public virtual string? LastErrorMessage { get; set; }

    /// <summary>Creation time (UTC).</summary>
    public virtual DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Update time (UTC).</summary>
    public virtual DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
