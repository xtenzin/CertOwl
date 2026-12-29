using CertOwl.Core.Models;

namespace CertOwl.Core.Abstractions;

/// <summary>Abstraction over "fetch a response body from a provider"; one implementation per provider.</summary>
public interface IIpFetcher
{
    /// <summary>Fetches the response body for the given provider and url.</summary>
    Task<IpFetchResult> FetchAsync(string provider, string url, CancellationToken ct = default);
}
