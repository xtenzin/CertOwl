using System.Collections.Concurrent;
using System.Text.RegularExpressions;
using CertOwl.Models;

namespace CertOwl.Services;

/// <summary>Fetch providers for public IP sources; only url is shipped initially (rule 21).</summary>
public static class IpProviders
{
    /// <summary>The url provider: fetch the configured show-IP service URL.</summary>
    public const string Url = "url";

    /// <summary>Checks whether a provider value is supported.</summary>
    public static bool IsSupported(string? provider) =>
        string.Equals(provider?.Trim(), Url, StringComparison.OrdinalIgnoreCase);
}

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

/// <summary>Abstraction over "fetch a response body from a provider"; one implementation per provider.</summary>
public interface IIpFetcher
{
    /// <summary>Fetches the response body for the given provider and url.</summary>
    Task<IpFetchResult> FetchAsync(string provider, string url, CancellationToken ct = default);
}

/// <summary>The url provider: one HTTP GET against the configured show-IP service.</summary>
public class UrlIpFetcher : IIpFetcher
{
    // A show-IP answer is a few bytes; the cap only guards against pointing a source at a huge file.
    private const int MaxResponseChars = 1024 * 1024;

    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    /// <inheritdoc />
    public async Task<IpFetchResult> FetchAsync(string provider, string url, CancellationToken ct = default)
    {
        if (!IpProviders.IsSupported(provider))
            return IpFetchResult.Failure(null, $"provider '{provider?.Trim()}' has no implementation.");
        if (string.IsNullOrWhiteSpace(url))
            return IpFetchResult.Failure(null, "url is required.");
        if (!Uri.TryCreate(url.Trim(), UriKind.Absolute, out var uri) ||
            (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            return IpFetchResult.Failure(null, $"invalid url '{url.Trim()}'.");

        try
        {
            using var resp = await Http.GetAsync(uri, ct);
            if (!resp.IsSuccessStatusCode)
                return IpFetchResult.Failure(null, $"HTTP {(int)resp.StatusCode} {resp.ReasonPhrase}");
            if (resp.Content.Headers.ContentLength > MaxResponseChars)
                return IpFetchResult.Failure(null, "response body is too large.");
            var body = await resp.Content.ReadAsStringAsync(ct);
            return IpFetchResult.Success(body.Length > MaxResponseChars ? body[..MaxResponseChars] : body);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            return IpFetchResult.Failure(null, e.Message);
        }
    }
}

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

/// <summary>The built-in parse rules of a public IP source (rule 21, rule 24).</summary>
public static class IpParser
{
    // Dotted quad; each match is validated octet-by-octet before being accepted.
    private static readonly Regex Ipv4Like = new(@"(?:\d{1,3}\.){3}\d{1,3}", RegexOptions.Compiled);

    // Any IP-ish token (digits, hex letters, colons, dots) scanned for IPv6 forms.
    private static readonly Regex IpToken = new(@"[0-9A-Fa-f:.]{2,}", RegexOptions.Compiled);

    /// <summary>Applies a parse rule to a response body.</summary>
    public static IpParseResult Parse(IpParseRule rule, string raw)
    {
        var text = (raw ?? string.Empty).Trim();
        if (text.Length == 0)
            return IpParseResult.Failure("empty response body.");
        return rule == IpParseRule.PlainIp ? ParsePlain(text) : ParseSmart(text);
    }

    // The body must be the IP itself; surrounding whitespace is already trimmed away.
    private static IpParseResult ParsePlain(string text)
    {
        if (!TryNormalize(text, out var ip, out var family))
            return IpParseResult.Failure($"response body is not a valid IP: '{Clip(text)}'.");
        return IpParseResult.Success(ip, family);
    }

    // IPv4 preferred (rule 21): the first valid dotted quad anywhere wins — which also strips an
    // IPv4-mapped IPv6 prefix by construction — otherwise the first valid IPv6 token wins.
    private static IpParseResult ParseSmart(string text)
    {
        foreach (Match m in Ipv4Like.Matches(text))
        {
            if (TryNormalize(m.Value, out var ip, out _))
                return IpParseResult.Success(ip, AddressFamily.Ipv4);
        }
        foreach (Match m in IpToken.Matches(text))
        {
            var token = m.Value.Trim('.');
            if (token.Contains(':') && TryNormalize(token, out var ip, out var family) && family == AddressFamily.Ipv6)
                return IpParseResult.Success(ip, family);
        }
        return IpParseResult.Failure($"no valid IP found in response: '{Clip(text)}'.");
    }

    // Parses one candidate and normalizes it (rule 24): an IPv4-mapped IPv6 (::ffff:1.2.3.4)
    // becomes its IPv4 form. The integer and hex notations of IPAddress are rejected by
    // requiring a dot or a colon, so a bare number is never read as an IP.
    private static bool TryNormalize(string candidate, out string ip, out AddressFamily family)
    {
        ip = string.Empty;
        family = default;
        if (string.IsNullOrWhiteSpace(candidate) || (!candidate.Contains('.') && !candidate.Contains(':')))
            return false;
        if (!System.Net.IPAddress.TryParse(candidate, out var addr))
            return false;
        if (addr.IsIPv4MappedToIPv6)
        {
            addr = addr.MapToIPv4();
            family = AddressFamily.Ipv4;
        }
        else if (addr.AddressFamily == System.Net.Sockets.AddressFamily.InterNetwork)
            family = AddressFamily.Ipv4;
        else if (addr.AddressFamily == System.Net.Sockets.AddressFamily.InterNetworkV6)
            family = AddressFamily.Ipv6;
        else
            return false;
        ip = addr.ToString();
        return true;
    }

    // Keeps error messages bounded; a show-IP body is tiny, but a misconfigured URL can return anything.
    private static string Clip(string text) => text.Length <= 120 ? text : text[..120] + "...";
}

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

/// <summary>Fetches the current public IP from a configured source and applies its parse rule (rules 21, 24, 29, 34).</summary>
public class IpSourceService
{
    // Rule 34: a successful result is reused per source for this long. Failures and empty
    // results are never cached, so the worst case is the pre-cache behaviour.
    private static readonly TimeSpan CacheTtl = TimeSpan.FromSeconds(5);

    private readonly IIpFetcher _fetcher;
    private readonly IIpSourceSnapshotStore _snapshotStore;
    private readonly Func<DateTime> _utcNow;

    // One entry and one gate per source content key (id + provider + url + parse rule); the gate
    // merges concurrent expiries into a single real request (rule 34, single flight).
    private readonly ConcurrentDictionary<string, CacheEntry> _cache = new();
    private readonly ConcurrentDictionary<string, SemaphoreSlim> _gates = new();

    /// <summary>Constructor for production use.</summary>
    public IpSourceService(IIpFetcher fetcher, IIpSourceSnapshotStore snapshotStore) : this(fetcher, snapshotStore, () => DateTime.UtcNow)
    {
    }

    /// <summary>Constructor with an injectable clock, letting tests expire the cache instantly.</summary>
    internal IpSourceService(IIpFetcher fetcher, IIpSourceSnapshotStore snapshotStore, Func<DateTime> utcNow)
    {
        _fetcher = fetcher;
        _snapshotStore = snapshotStore;
        _utcNow = utcNow;
    }

    /// <summary>One cached fetch-and-parse result with its expiry moment.</summary>
    private sealed record CacheEntry(IpSourceTestOutcome Outcome, DateTime ExpiresAt);

    /// <summary>Runs one fetch-and-parse pass for unsaved parameters; the test operation never touches any record (rule 29) and never uses the cache (rule 34).</summary>
    public async Task<IpSourceTestOutcome> TestAsync(string provider, IpParseRule parseRule, string url, CancellationToken ct = default)
    {
        var fetch = await _fetcher.FetchAsync(provider, url, ct);
        if (!fetch.Ok)
            return IpSourceTestOutcome.Fail(fetch.Raw, fetch.Error!);
        var parse = IpParser.Parse(parseRule, fetch.Raw!);
        if (!parse.Ok)
            return IpSourceTestOutcome.Fail(fetch.Raw, parse.Error!);
        return IpSourceTestOutcome.Ok(fetch.Raw!, parse.Ip!, parse.Family!.Value);
    }

    /// <summary>Fetches and parses the current IP of a saved source; the caller verifies the family
    /// against the source's declared one. Automatic runs reuse a fresh cached result (rule 34);
    /// manual runs pass <c>bypassCache: true</c> to force a real request.</summary>
    public async Task<IpSourceTestOutcome> FetchCurrentAsync(PublicIpSource source, bool bypassCache, CancellationToken ct = default)
    {
        if (!DdnsEnumMap.TryParseRuleFromDb(source.ParseRule, out var rule))
            return IpSourceTestOutcome.Fail(null, $"ip source '{source.Name}' has an unknown parse rule '{source.ParseRule}'.");
        var key = $"{source.Id}|{source.Provider}|{source.Url}|{source.ParseRule}";
        if (!bypassCache && TryGetFresh(key, out var cached))
            return cached;
        var gate = _gates.GetOrAdd(key, _ => new SemaphoreSlim(1, 1));
        await gate.WaitAsync(ct);
        try
        {
            // Single flight: whoever arrives second finds the first one's fresh result.
            if (!bypassCache && TryGetFresh(key, out cached))
                return cached;
            var outcome = await TestAsync(source.Provider, rule, source.Url, ct);
            // Rule 34: only a successful, non-empty result is cached.
            if (outcome.ErrorMessage == null && !string.IsNullOrEmpty(outcome.Ip))
                _cache[key] = new CacheEntry(outcome, _utcNow().Add(CacheTtl));
            // Rule 38: a real fetch refreshes the source snapshot; cache hits never get here.
            await _snapshotStore.RecordAsync(source.Id, outcome, ct);
            return outcome;
        }
        finally
        {
            gate.Release();
        }
    }

    // True when the source has a cached result that is still inside its buffer window.
    private bool TryGetFresh(string key, out IpSourceTestOutcome outcome)
    {
        outcome = null!;
        if (_cache.TryGetValue(key, out var entry) && _utcNow() < entry.ExpiresAt)
        {
            outcome = entry.Outcome;
            return true;
        }
        return false;
    }
}
