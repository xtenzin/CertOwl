using System;
using System.Collections.Generic;

namespace CertOwl.Services;

/// <summary>
/// Unified cloud-side handling of the DDNS record description (rule 33). The vendors themselves accept
/// far more (Huawei Cloud rejects record-set descriptions longer than 255 characters, error DNS.0305,
/// verified against the live API; Tencent Cloud DNSPod documents no limit for Remark), but a DNS record
/// note never needs to be long, so every provider that carries a description is clipped to one uniform
/// 48-character cap to keep the sync predictable; Alibaba Cloud DNS has no description field on its
/// record API and never receives one.
/// </summary>
public static class DnsRecordDescription
{
    /// <summary>Local storage limit for the description in characters; the API validates against it.</summary>
    public const int LocalLimit = 512;

    /// <summary>The uniform character cap sent to any provider that carries a description field.</summary>
    public const int CloudLimit = 48;

    private static readonly HashSet<string> WithDescriptionField = new(StringComparer.OrdinalIgnoreCase)
    {
        "huaweicloud",
        "tencentcloud",
    };

    /// <summary>The character cap a provider accepts for the description, or null when it has no such field.</summary>
    /// <param name="providerType">The DNS provider type, e.g. huaweicloud.</param>
    /// <returns>The uniform cap in characters, or null when the provider carries no description.</returns>
    public static int? CapFor(string? providerType)
        => WithDescriptionField.Contains(providerType ?? string.Empty) ? CloudLimit : null;

    /// <summary>
    /// Clips the description to the provider cap; null, empty or whitespace stays null so callers
    /// can tell "unset" from "set". Over-long text is truncated, never rejected, per rule 33.
    /// </summary>
    /// <param name="description">The record description as stored locally.</param>
    /// <param name="cap">The provider cap from <see cref="CapFor"/>, or null.</param>
    /// <returns>The clipped description, or null when unset.</returns>
    public static string? Clip(string? description, int? cap)
    {
        var text = description?.Trim();
        if (string.IsNullOrEmpty(text))
            return null;
        if (cap is int limit && text.Length > limit)
            text = text[..limit];
        return text;
    }
}
