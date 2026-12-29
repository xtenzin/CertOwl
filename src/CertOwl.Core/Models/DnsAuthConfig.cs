using System;

namespace CertOwl.Core.Models;

/// <summary>DNS credential config. Stores the credentials of a DNS provider.</summary>
public class DnsAuthConfig
{
    /// <summary>Primary key, auto-increment integer.</summary>
    public virtual int Id { get; set; }

    /// <summary>Provider type (e.g. HuaweiCloud).</summary>
    public virtual string ProviderType { get; set; } = string.Empty;

    /// <summary>Access Key ID.</summary>
    public virtual string AccessKeyId { get; set; } = string.Empty;

    /// <summary>Access Key Secret, stored as <c>v1.</c> AES-256-GCM ciphertext (see <see cref="Services.SecretCipher"/>). The Access Key ID is not secret and stays in the clear.</summary>
    public virtual string AccessKeySecret { get; set; } = string.Empty;

    /// <summary>Config name, user-defined, used to tell multiple AKs apart, e.g. production-primary-domain-Huawei.</summary>
    public virtual string Name { get; set; } = string.Empty;

    /// <summary>DNS provider region, e.g. cn-north-4; required for HuaweiCloud, optional for other vendors.</summary>
    public virtual string Region { get; set; } = string.Empty;

    /// <summary>Creation time (UTC).</summary>
    public virtual DateTime CreatedAt { get; set; } = DateTime.UtcNow;

    /// <summary>Update time (UTC).</summary>
    public virtual DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
