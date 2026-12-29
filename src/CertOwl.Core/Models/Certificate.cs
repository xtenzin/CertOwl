using System;

namespace CertOwl.Core.Models;

/// <summary>Certificate. Stores certificate information and metadata.</summary>
public class Certificate
{
    /// <summary>Primary key, auto-increment integer.</summary>
    public int Id { get; set; }

    /// <summary>Foreign key → Domain.Id.</summary>
    public int DomainId { get; set; }

    /// <summary>Domain name snapshot.</summary>
    public string DomainName { get; set; } = string.Empty;

    /// <summary>Type: Single or Wildcard.</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>Issuance authority (e.g. Let's Encrypt).</summary>
    public string Issuer { get; set; } = string.Empty;

    /// <summary>Certificate directory path.</summary>
    public string CertPath { get; set; } = string.Empty;

    /// <summary>Contents of fullchain.pem.</summary>
    public string FullchainPem { get; set; } = string.Empty;

    /// <summary>Contents of key.pem.</summary>
    public string KeyPem { get; set; } = string.Empty;

    /// <summary>Issuance date (UTC).</summary>
    public DateTime IssuedAt { get; set; }

    /// <summary>Expiry date (UTC).</summary>
    public DateTime ExpiresAt { get; set; }

    /// <summary>Status: Issued/Renewing/RenewFailed/Expired.</summary>
    public string Status { get; set; } = "Issued";

    /// <summary>Renewal count.</summary>
    public int RenewalCount { get; set; }

    /// <summary>Creation time (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Update time (UTC).</summary>
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
