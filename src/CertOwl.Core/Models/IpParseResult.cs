namespace CertOwl.Core.Models;

/// <summary>Outcome of applying a parse rule to a response body.</summary>
/// <param name="Ok">Whether a valid IP was obtained.</param>
/// <param name="Ip">The normalized IP; null on failure.</param>
/// <param name="Family">The address family of the IP; null on failure.</param>
/// <param name="Error">Why parsing failed; null on success.</param>
public record IpParseResult(bool Ok, string? Ip, AddressFamily? Family, string? Error)
{
    /// <summary>A successful parse.</summary>
    public static IpParseResult Success(string ip, AddressFamily family) => new(true, ip, family, null);

    /// <summary>A failed parse.</summary>
    public static IpParseResult Failure(string error) => new(false, null, null, error);
}
