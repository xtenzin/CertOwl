namespace CertOwl.Core.Models;

/// <summary>Outcome of one raw fetch: the response body when the fetch itself succeeded.</summary>
/// <param name="Ok">Whether the HTTP fetch succeeded.</param>
/// <param name="Raw">The response body; null when the fetch failed before a body existed.</param>
/// <param name="Error">Why the fetch failed; null on success.</param>
public record IpFetchResult(bool Ok, string? Raw, string? Error)
{
    /// <summary>A successful fetch carrying the response body.</summary>
    public static IpFetchResult Success(string raw) => new(true, raw, null);

    /// <summary>A failed fetch; the raw body is kept when one existed.</summary>
    public static IpFetchResult Failure(string? raw, string error) => new(false, raw, error);
}
