using System;

namespace CertOwl.Core.Models;

/// <summary>Domain. Stores domain project information.</summary>
public class Domain
{
    /// <summary>Primary key, auto-increment integer.</summary>
    public int Id { get; set; }

    /// <summary>Domain name (e.g. example.com or *.example.com).</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>Type: Single or Wildcard.</summary>
    public string Type { get; set; } = string.Empty;

    /// <summary>Foreign key → DnsAuthConfig.Id.</summary>
    public int DnsAuthConfigId { get; set; }

    /// <summary>Contact email for certificate issuance (optional). When empty, issuance auto-generates certowl@{root domain}.</summary>
    public string? ContactEmail { get; set; }

    /// <summary>Issuer selection: the provider string of the issuer implementation this domain uses (rule 39).
    /// Empty means unbound; existing rows are bound once at startup according to the legacy CA switch.</summary>
    public string Issuer { get; set; } = string.Empty;

    /// <summary>Status: Pending/Issued/Renewing/RenewFailed/Expired.</summary>
    public string Status { get; set; } = "Pending";

    /// <summary>Creation time (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Update time (UTC).</summary>
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>The associated DNS credential config.</summary>
    public DnsAuthConfig DnsAuthConfig { get; set; } = null!;
}
