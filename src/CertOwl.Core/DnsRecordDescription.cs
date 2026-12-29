using System;
using System.Collections.Generic;

namespace CertOwl.Core;

/// <summary>
/// Unified cloud-side handling of the DDNS record description (rule 33). The vendors themselves accept
/// far more (Huawei Cloud rejects record-set descriptions longer than 255 characters, error DNS.0305,
/// verified against the live API; Tencent Cloud DNSPod documents no limit for Remark), but a DNS record
/// note never needs to be long, so every provider that carries a description clips to one uniform
/// 48-character cap (<see cref="CloudLimit"/>) to keep the sync predictable. Which providers carry a
/// description field, and how much they accept, is decided by the platform implementation classes
/// (P2-02 1.10); Alibaba Cloud DNS has no description field on its record API and never receives one.
/// </summary>
public static class DnsRecordDescription
{
    /// <summary>Local storage limit for the description in characters; the API validates against it.</summary>
    public const int LocalLimit = 512;

    /// <summary>The uniform character cap sent to any provider that carries a description field.</summary>
    public const int CloudLimit = 48;

    /// <summary>
    /// Clips the description to the provider cap; null, empty or whitespace stays null so callers
    /// can tell "unset" from "set". Over-long text is truncated, never rejected, per rule 33.
    /// </summary>
    /// <param name="description">The record description as stored locally.</param>
    /// <param name="cap">The provider's own cap, or null when the caller keeps the text as-is.</param>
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
