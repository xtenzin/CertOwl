using System;

namespace CertOwl.Core.Models;

/// <summary>Activity log. Records business operations and API activity.</summary>
public class ActivityLog
{
    /// <summary>Primary key, auto-increment integer.</summary>
    public virtual int Id { get; set; }

    /// <summary>Target entity type: domain (certificate domain) or ddns_record (DDNS record); paired with TargetId; both null means a system-level operation.</summary>
    public virtual string? TargetType { get; set; }

    /// <summary>Target entity id; paired with TargetType. No foreign key is enforced: logs outlive the entity for traceability.</summary>
    public virtual int? TargetId { get; set; }

    /// <summary>Operation type: Issue/Renew/Format/Distribute.</summary>
    public virtual string ActionType { get; set; } = string.Empty;

    /// <summary>Details (JSON format).</summary>
    public virtual string? Detail { get; set; }

    /// <summary>Result: Success or Failure.</summary>
    public virtual string Result { get; set; } = string.Empty;

    /// <summary>Error message.</summary>
    public virtual string? ErrorMessage { get; set; }

    /// <summary>Source IP of the request.</summary>
    public virtual string? IpAddress { get; set; }

    /// <summary>Masked form of the API KEY carried by the request (first 3***last 3); null when none was carried.</summary>
    public virtual string? ApiKeyMask { get; set; }

    /// <summary>Creation time (UTC).</summary>
    public virtual DateTime CreatedAt { get; set; } = DateTime.UtcNow;
}
