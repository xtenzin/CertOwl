using System;

namespace CertOwl.Core.Models;

/// <summary>DNS credential config. Stores the credentials of a DNS provider.</summary>
public class DnsAuthConfig
{
    /// <summary>Primary key, auto-increment integer.</summary>
    public int Id { get; set; }

    /// <summary>Provider type (e.g. HuaweiCloud).</summary>
    public string ProviderType { get; set; } = string.Empty;

    /// <summary>Access Key ID.</summary>
    public string AccessKeyId { get; set; } = string.Empty;

    /// <summary>Access Key Secret, stored as <c>v1.</c> AES-256-GCM ciphertext (see <see cref="Services.SecretCipher"/>). The Access Key ID is not secret and stays in the clear.</summary>
    public string AccessKeySecret { get; set; } = string.Empty;

    /// <summary>Config name, user-defined, used to tell multiple AKs apart, e.g. production-primary-domain-Huawei.</summary>
    public string Name { get; set; } = string.Empty;

    /// <summary>DNS provider region, e.g. cn-north-4; required for HuaweiCloud, optional for other vendors.</summary>
    public string Region { get; set; } = string.Empty;

    /// <summary>Creation time (UTC).</summary>
    public DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Update time (UTC).</summary>
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
