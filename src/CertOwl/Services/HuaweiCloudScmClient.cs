using System.Text;
using System.Text.Json;
using CertOwl.Models;
using HuaweiCloud.SDK.Core;
using HuaweiCloud.SDK.Core.Auth;

namespace CertOwl.Services;

/// <summary>
/// Certificate hosting operations, one implementation per cloud vendor. Exists so the sync
/// orchestration can be tested without any network: the Huawei Cloud implementation signs REST
/// calls with the official SDK core (there is no official .NET SDK for SCM on NuGet).
/// </summary>
public interface IScmClient
{
    /// <summary>The DnsAuthConfig.ProviderType value this implementation serves, e.g. huaweicloud.</summary>
    string ProviderType { get; }

    /// <summary>True when this hosting service addresses endpoints by the credential's region (Huawei Cloud),
    /// so a missing region is a config error; false for global / fixed-region services.</summary>
    bool RegionRequired { get; }

    /// <summary>
    /// The region this hosting service runs in: the credential's region when <see cref="RegionRequired"/>,
    /// a fixed service region for global services (reported in the region step).
    /// </summary>
    /// <param name="credential">AK/SK + optional region.</param>
    /// <returns>The effective region reported in the region step.</returns>
    string EffectiveRegion(DnsAuthConfig credential);

    /// <summary>The vendor grant a step needs, e.g. scm:cert:list; null when the vendor has no such naming.</summary>
    /// <param name="step">Step code (e.g. <see cref="SyncCodes.StepScmList"/>).</param>
    string? ActionForStep(string step);

    /// <summary>Maps a client exception to the shared error code plus args (vendor-specific exception shapes live here).</summary>
    /// <param name="e">Exception thrown by this client's calls.</param>
    /// <param name="region">Effective service region (used for network hints).</param>
    /// <param name="step">Step code the failure happened in, for the grant hint.</param>
    (string Code, Dictionary<string, string> Args) DescribeError(Exception e, string? region, string? step);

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
/// scm.&lt;region&gt;.myhuaweicloud.com. The hosting APIs (verified against cn-north-4) are NOT
/// project-scoped: list GET /v3/scm/certificates?primary_only=false (limit/offset are rejected),
/// import POST /v3/scm/certificates/import (the certificate field carries the FULL chain, chain
/// stays empty; the response returns certificate_id), delete DELETE /v3/scm/certificates/{id}.
/// SCM has no "update" call, so a sync imports the new version and deletes the old one.
/// Errors surface as ServiceResponseException so the shared DescribeError mapping applies.
/// </summary>
public class HuaweiCloudScmClient : IScmClient
{
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(60) };

    /// <inheritdoc />
    public string ProviderType => "huaweicloud";

    /// <inheritdoc />
    /// <remarks>SCM endpoints are per-region (scm.&lt;region&gt;.myhuaweicloud.com), so the region is required.</remarks>
    public bool RegionRequired => true;

    /// <inheritdoc />
    public string EffectiveRegion(DnsAuthConfig credential) => credential.Region.Trim();

    /// <inheritdoc />
    public string? ActionForStep(string step) => step switch
    {
        SyncCodes.StepScmList => "scm:cert:list",
        SyncCodes.StepScmImport => "scm:cert:import",
        SyncCodes.StepScmDeleteOld => "scm:cert:delete",
        _ => null,
    };

    /// <inheritdoc />
    public (string Code, Dictionary<string, string> Args) DescribeError(Exception e, string? region, string? step)
    {
        var r = region?.Trim();
        var endpoints = string.IsNullOrEmpty(r)
            ? "scm.<region>.myhuaweicloud.com, iam.<region>.myhuaweicloud.com"
            : $"scm.{r}.myhuaweicloud.com, iam.{r}.myhuaweicloud.com";
        return HuaweiCloudDnsProvider.DescribeError(e, r, ActionForStep(step!), endpoints);
    }

    /// <summary>SCM endpoint for a region.</summary>
    /// <param name="region">Region id, e.g. cn-north-4.</param>
    /// <returns>Base URL without trailing slash.</returns>
    public static string BuildEndpoint(string region) =>
        $"https://scm.{region.Trim()}.myhuaweicloud.com";

    /// <inheritdoc />
    public async Task<IReadOnlyList<(string Id, string Name)>> ListAsync(DnsAuthConfig credential, CancellationToken ct = default)
    {
        var json = await SendAsync(credential, "GET", "/v3/scm/certificates?primary_only=false", null, ct);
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
        // the hosting import wants the full chain (leaf + intermediates) in "certificate"; a leaf-only
        // certificate is rejected with SCM.0109 ("cert chain length must be more than 1")
        var payload = JsonSerializer.Serialize(new Dictionary<string, string>
        {
            ["name"] = name,
            ["certificate"] = certPem + (chainPem ?? string.Empty),
            ["private_key"] = keyPem,
            ["chain"] = string.Empty,
        });
        var json = await SendAsync(credential, "POST", "/v3/scm/certificates/import", payload, ct);
        using var doc = JsonDocument.Parse(json);
        if (!doc.RootElement.TryGetProperty("certificate_id", out var idEl) || string.IsNullOrEmpty(idEl.GetString()))
            throw new InvalidOperationException("SCM import returned no certificate id.");
        return idEl.GetString()!;
    }

    /// <inheritdoc />
    public async Task DeleteAsync(DnsAuthConfig credential, string id, CancellationToken ct = default)
    {
        await SendAsync(credential, "DELETE", $"/v3/scm/certificates/{id}", null, ct);
    }

    /// <summary>
    /// Resolves the project id of a region through IAM (after ProcessAuthParams the SDK exposes
    /// it via GetPathParamDictionary — the mechanism the SDK's own clients use to fill
    /// {project_id}). Callers pass the SERVICE's region, which for global services (CDN) is not
    /// the credential's DNS region. Low-frequency calls, no cache.
    /// </summary>
    internal static string ResolveProjectId(DnsAuthConfig credential, string region)
    {
        var http = new SdkHttpClient("scm", HttpConfig.GetDefaultConfig(), null, false, Microsoft.Extensions.Logging.LogLevel.Warning);
        var basic = new BasicCredentials(credential.AccessKeyId, credential.AccessKeySecret);
        basic.ProcessAuthParams(http, region.Trim());
        if (!basic.GetPathParamDictionary().TryGetValue("project_id", out var projectId) || string.IsNullOrEmpty(projectId))
            throw new InvalidOperationException($"IAM returned no project id for region {region} (check the region and the AK's IAM permissions).");
        return projectId;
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
