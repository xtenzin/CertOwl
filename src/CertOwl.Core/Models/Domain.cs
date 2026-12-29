using System;

namespace CertOwl.Core.Models;

/// <summary>Domain. Stores domain project information.</summary>
public class Domain
{
    /// <summary>Primary key, auto-increment integer.</summary>
    public virtual int Id { get; set; }

    /// <summary>Domain name (e.g. example.com or *.example.com).</summary>
    public virtual string Name { get; set; } = string.Empty;

    /// <summary>Type: Single or Wildcard.</summary>
    public virtual string Type { get; set; } = string.Empty;

    /// <summary>Foreign key → DnsAuthConfig.Id.</summary>
    public virtual int DnsAuthConfigId { get; set; }

    /// <summary>Contact email for certificate issuance (optional). When empty, issuance auto-generates certowl@{root domain}.</summary>
    public virtual string? ContactEmail { get; set; }

    /// <summary>Issuer selection: the provider string of the issuer implementation this domain uses (rule 39).
    /// Empty means unbound; existing rows are bound once at startup according to the legacy CA switch.</summary>
    public virtual string Issuer { get; set; } = string.Empty;

    /// <summary>Status: Pending/Issued/Renewing/RenewFailed/Expired.</summary>
    public virtual string Status { get; set; } = "Pending";

    /// <summary>Creation time (UTC).</summary>
    public virtual DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Update time (UTC).</summary>
    public virtual DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>The associated DNS credential config.</summary>
    public virtual DnsAuthConfig DnsAuthConfig { get; set; } = null!;
}
