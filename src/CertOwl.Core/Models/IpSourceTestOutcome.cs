namespace CertOwl.Core.Models;

/// <summary>Outcome of one fetch-and-parse run: what a test shows, and what a DDNS update consumes.</summary>
/// <param name="RawResponse">The raw response body; empty when the fetch failed before a body existed.</param>
/// <param name="Ip">The parsed IP; null when parsing or fetching failed.</param>
/// <param name="AddressFamily">The address family of the parsed IP; null when nothing was parsed.</param>
/// <param name="ErrorMessage">Why the run failed; null on success.</param>
public record IpSourceTestOutcome(string RawResponse, string? Ip, AddressFamily? AddressFamily, string? ErrorMessage)
{
    /// <summary>A successful run.</summary>
    public static IpSourceTestOutcome Ok(string raw, string ip, AddressFamily family) => new(raw, ip, family, null);

    /// <summary>A failed run; the raw body is kept when one existed.</summary>
    public static IpSourceTestOutcome Fail(string? raw, string error) => new(raw ?? string.Empty, null, null, error);
}
