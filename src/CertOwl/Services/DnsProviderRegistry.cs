using CertOwl.Core.Models;

namespace CertOwl.Services;

/// <summary>Registry of DNS providers the system supports (used for domain ownership verification).</summary>
public static class DnsProviderRegistry
{
    /// <summary>
    /// DNS provider definition.
    /// </summary>
    /// <param name="ProviderKey">Provider id (e.g. huaweicloud), the value set of <see cref="CertOwl.Core.Models.DnsAuthConfig.ProviderType"/>.</param>
    /// <param name="DisplayName">English display name; the UI keeps its own key → localized label table and does not rely on this for localization.</param>
    public record DnsProvider(string ProviderKey, string DisplayName);

    /// <summary>All supported DNS providers, indexed by ProviderKey.</summary>
    public static readonly DnsProvider[] All =
    [
        new("huaweicloud",  "Huawei Cloud"),
        new("aliyun",       "Alibaba Cloud"),
        new("tencentcloud", "Tencent Cloud"),
    ];

    /// <summary>Gets the display name for a provider id; unknown ids are returned as-is.</summary>
    public static string GetDisplayName(string providerKey)
    {
        return All.FirstOrDefault(p => p.ProviderKey == providerKey)?.DisplayName ?? providerKey;
    }

    /// <summary>Checks whether a provider id is supported.</summary>
    public static bool IsSupported(string providerKey)
    {
        return All.Any(p => p.ProviderKey == providerKey);
    }
}
