using System.Text;
using System.Text.Json;
using CertOwl.Models;
using HuaweiCloud.SDK.Core;
using HuaweiCloud.SDK.Core.Auth;

namespace CertOwl.Services;

/// <summary>
/// Certificate hosting (SCM) operations. Exists so the sync orchestration can be tested
/// without any network: the Huawei Cloud implementation signs REST calls with the official
/// SDK core (there is no official .NET SDK for SCM on NuGet).
/// </summary>
public interface IScmClient
{
    /// <summary>Lists hosted certificates; returns (id, name) pairs.</summary>
    /// <param name="credential">AK/SK + region.</param>
    /// <param name="ct">Cancellation token.</param>
    Task<IReadOnlyList<(string Id, string Name)>> ListAsync(DnsAuthConfig credential, CancellationToken ct = default);

    /// <summary>Imports a certificate into hosting and returns the new certificate id.</summary>
    /// <param name="credential">AK/SK + region.</param>
    /// <param name="name">Hosting certificate name.</param>
    /// <param name="certPem">Leaf certificate PEM.</param>
    /// <param name="keyPem">Private key PEM.</param>
    /// <param name="chainPem">Intermediate chain PEM (may be empty).</param>
    /// <param name="ct">Cancellation token.</param>
    Task<string> ImportAsync(DnsAuthConfig credential, string name, string certPem, string keyPem, string chainPem, CancellationToken ct = default);

    /// <summary>Deletes a hosted certificate by id.</summary>
    /// <param name="credential">AK/SK + region.</param>
    /// <param name="id">Certificate id.</param>
    /// <param name="ct">Cancellation token.</param>
    Task DeleteAsync(DnsAuthConfig credential, string id, CancellationToken ct = default);
}

/// <summary>
/// Huawei Cloud SCM (certificate hosting) client over signed REST. Signing reuses the official
/// SDK core used by the DNS provider: BasicCredentials + Signer produce the X-Sdk-Date and
/// Authorization headers; the request is then sent with HttpClient. Endpoints follow
/// scm.&lt;region&gt;.myhuaweicloud.com; APIs are v3 (/v3/scm/certificates).
/// SCM has no "update" call, so a sync imports the new version and deletes the old one.
/// Errors surface as ServiceResponseException so the shared DescribeError mapping applies.
/// </summary>
public class HuaweiCloudScmClient : IScmClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };
    private static readonly JsonSerializerOptions JsonOpts = new() { PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower };

    /// <summary>SCM endpoint for a region.</summary>
    /// <param name="region">Region id, e.g. cn-north-4.</param>
    /// <returns>Base URL without trailing slash.</returns>
    public static string BuildEndpoint(string region) =>
        $"https://scm.{region.Trim()}.myhuaweicloud.com";

    /// <inheritdoc />
    public async Task<IReadOnlyList<(string Id, string Name)>> ListAsync(DnsAuthConfig credential, CancellationToken ct = default)
    {
        var json = await SendAsync(credential, "GET", "/v3/scm/certificates?limit=100&offset=0", null, ct);
        using var doc = JsonDocument.Parse(json);
        var list = new List<(string, string)>();
        if (doc.RootElement.TryGetProperty("certificates", out var certs))
        {
            foreach (var c in certs.EnumerateArray())
            {
                var id = c.TryGetProperty("id", out var i) ? i.GetString() : null;
                var name = c.TryGetProperty("name", out var n) ? n.GetString() : null;
                if (!string.IsNullOrEmpty(id) && !string.IsNullOrEmpty(name))
                    list.Add((id!, name!));
            }
        }
        return list;
    }

    /// <inheritdoc />
    public async Task<string> ImportAsync(DnsAuthConfig credential, string name, string certPem, string keyPem, string chainPem, CancellationToken ct = default)
    {
        var payload = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["name"] = name,
            ["certificate"] = certPem,
            ["private_key"] = keyPem,
            ["chain"] = chainPem ?? string.Empty,
        });
        var json = await SendAsync(credential, "POST", "/v3/scm/certificates", payload, ct);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("id", out var idEl) || string.IsNullOrEmpty(idEl.GetString()))
            throw new InvalidOperationException("SCM import returned no certificate id.");
        return idEl.GetString()!;
    }

    /// <inheritdoc />
    public async Task DeleteAsync(DnsAuthConfig credential, string id, CancellationToken ct = default)
    {
        await SendAsync(credential, "DELETE", $"/v3/scm/certificates/{id}", null, ct);
    }

    /// <summary>Signs and sends one SCM call; non-2xx becomes a ServiceResponseException for the shared error mapping.</summary>
    private static async Task<string> SendAsync(DnsAuthConfig credential, string method, string path, string? jsonBody, CancellationToken ct)
    {
        var url = BuildEndpoint(credential.Region) + path;
        var request = new HuaweiCloud.SDK.Core.HttpRequest(
            method,
            "application/json",
            new Uri(url),
            new System.Net.WebHeaderCollection(),
            jsonBody,
            null,
            SigningAlgorithm.HmacSha256,
            true);
        var credentials = new BasicCredentials(credential.AccessKeyId, credential.AccessKeySecret);
        Signer.GetInstance().Sign(request, credentials);

        using var message = request.ToHttpRequestMessage();
        using var response = await Http.SendAsync(message, ct);
        var body = await response.Content.ReadAsStringAsync(ct);
        if (!response.IsSuccessStatusCode)
            throw MapStatus(response, body);
        return body;
    }

    /// <summary>Turns a non-2xx response into ServiceResponseException, extracting the provider error fields when present.</summary>
    private static ServiceResponseException MapStatus(HttpResponseMessage response, string body)
    {
        string code = string.Empty, msg = body;
        try
        {
            using var doc = JsonDocument.Parse(body);
            if (doc.RootElement.TryGetProperty("error_code", out var ec))
                code = ec.GetString() ?? string.Empty;
            if (doc.RootElement.TryGetProperty("error_msg", out var em))
                msg = em.GetString() ?? body;
        }
        catch (JsonException)
        {
            // non-JSON error body: keep the raw text
        }
        return new ServiceResponseException((int)response.StatusCode, new SdkError { ErrorCode = code, ErrorMsg = msg });
    }
}
