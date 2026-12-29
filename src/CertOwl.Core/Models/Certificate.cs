using System;

namespace CertOwl.Core.Models;

/// <summary>Certificate. Stores certificate information and metadata.</summary>
public class Certificate
{
    /// <summary>Primary key, auto-increment integer.</summary>
    public virtual int Id { get; set; }

    /// <summary>Foreign key → Domain.Id.</summary>
    public virtual int DomainId { get; set; }

    /// <summary>Domain name snapshot.</summary>
    public virtual string DomainName { get; set; } = string.Empty;

    /// <summary>Type: Single or Wildcard.</summary>
    public virtual string Type { get; set; } = string.Empty;

    /// <summary>Issuance authority (e.g. Let's Encrypt).</summary>
    public virtual string Issuer { get; set; } = string.Empty;

    /// <summary>Certificate directory path.</summary>
    public virtual string CertPath { get; set; } = string.Empty;

    /// <summary>Contents of fullchain.pem.</summary>
    public virtual string FullchainPem { get; set; } = string.Empty;

    /// <summary>Contents of key.pem.</summary>
    public virtual string KeyPem { get; set; } = string.Empty;

    /// <summary>Issuance date (UTC).</summary>
    public virtual DateTime IssuedAt { get; set; }

    /// <summary>Expiry date (UTC).</summary>
    public virtual DateTime ExpiresAt { get; set; }

    /// <summary>Status: Issued/Renewing/RenewFailed/Expired.</summary>
    public virtual string Status { get; set; } = "Issued";

    /// <summary>Renewal count.</summary>
    public virtual int RenewalCount { get; set; }

    /// <summary>Creation time (UTC).</summary>
    public virtual DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Update time (UTC).</summary>
    public virtual DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
