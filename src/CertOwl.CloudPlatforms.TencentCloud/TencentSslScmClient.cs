using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using Microsoft.Extensions.Logging;
using TencentCloud.Common;
using TencentCloud.Common.Profile;
using TencentCloud.Ssl.V20191205;
using TencentCloud.Ssl.V20191205.Models;

namespace CertOwl.CloudPlatforms.TencentCloud;

/// <summary>
/// Tencent Cloud certificate hosting ("certificate 2.0" store) client on the official SDK
/// (TencentCloudSDK.Ssl, API version 2019-12-05). Request and response shapes verified against
/// SDK 3.0.1532 by reflection. SSL 2.0 is a global product addressed through one region
/// (ap-guangzhou): the credential's Region field is not used, unlike Huawei Cloud's per-region SCM.
/// The store has no "update" call, so a sync uploads the new certificate and deletes the old one.
/// UploadCertificate{CertificatePublicKey, CertificatePrivateKey, Alias} returns the string
/// CertificateId; CertificatePublicKey carries the FULL chain (leaf first, intermediates
/// appended — one field, no separate chain field exists). The stable name CertOwl uses at the
/// vendor lives in Alias, which is how the orchestration finds the previous certificate
/// (DescribeCertificates{Upload=1} + Alias match).
/// The client profile pins Language=EN_US so provider errors come back in English, and the shared
/// Tencent exception mapping in <see cref="TencentCloudDnsProvider.DescribeError"/> applies.
/// </summary>
internal class TencentSslScmClient : IScmClient
{
    private const string ServiceRegion = "ap-guangzhou";

    // Transient egress failures (TLS drops) are retried a bounded number of times,
    // matching TencentCloudDnsProvider: one blip must not fail an otherwise valid call.
    private const int NetworkRetryAttempts = 3;
    private const int NetworkRetrySeconds = 2;

    // Test seam for the pause between retries; defaults to the real Task.Delay.
    internal Func<TimeSpan, CancellationToken, Task> RetryDelay { get; set; } = Task.Delay;

    // Which hosts to open in the server's egress firewall.
    internal const string NetEndpoints = "sslv2.tencentcloudapi.com";

    // Test seam: receives each request object and returns its response (recording fake).
    internal delegate Task<object> SendHandler(object request);

    private readonly ILogger<TencentSslScmClient>? _logger;
    private readonly SendHandler? _sender;

    /// <summary>Constructor.</summary>
    public TencentSslScmClient()
    {
    }

    // DI constructor: the logger records transient network retries.
    public TencentSslScmClient(ILogger<TencentSslScmClient> logger)
    {
        _logger = logger;
    }

    // Test seam: records requests and replays canned responses instead of calling the network.
    internal TencentSslScmClient(SendHandler sender)
    {
        _sender = sender;
    }

    /// <inheritdoc />
    public string ProviderType => "tencentcloud";

    /// <inheritdoc />
    /// <remarks>SSL 2.0 is global (one region), so the credential's region is not required.</remarks>
    public bool RegionRequired => false;

    /// <inheritdoc />
    public string EffectiveRegion(DnsAuthConfig credential) => ServiceRegion;

    /// <inheritdoc />
    public string? ActionForStep(string step) => step switch
    {
        SyncCodes.StepScmList => "ssl:DescribeCertificates",
        SyncCodes.StepScmImport => "ssl:UploadCertificate",
        SyncCodes.StepScmDeleteOld => "ssl:DeleteCertificate",
        _ => null,
    };

    /// <inheritdoc />
    public (string Code, Dictionary<string, string> Args) DescribeError(Exception e, string? region, string? step) =>
        TencentCloudDnsProvider.DescribeError(e, region, ActionForStep(step!), NetEndpoints);

    /// <inheritdoc />
    public async Task<IReadOnlyList<(string Id, string Name)>> ListAsync(DnsAuthConfig credential, CancellationToken ct = default)
    {
        var list = new List<(string, string)>();
        ulong offset = 0;
        const ulong size = 100;
        while (true)
        {
            var resp = await Send<DescribeCertificatesResponse>(credential, new DescribeCertificatesRequest
            {
                Upload = 1, // uploaded (hosted) certificates only, not purchased orders
                Offset = offset,
                Limit = size,
            });
            var page = resp.Certificates ?? Array.Empty<Certificates>();
            foreach (var c in page)
                if (!string.IsNullOrEmpty(c.CertificateId))
                    list.Add((c.CertificateId!, c.Alias ?? string.Empty));
            if ((ulong)page.Length < size)
                break;
            offset += size;
        }
        return list;
    }

    /// <inheritdoc />
    public async Task<string> ImportAsync(DnsAuthConfig credential, string name, string certPem, string keyPem, string chainPem, CancellationToken ct = default)
    {
        // one public-key field carries the full chain (leaf first); there is no separate chain
        // field. The vendor parser rejects PEM blocks glued on one line (the caller trims each
        // part), so join with explicit newlines and normalise CRLF (the signer's PEM writer
        // emits CRLF for the key).
        var resp = await Send<UploadCertificateResponse>(credential, new UploadCertificateRequest
        {
            Alias = name,
            CertificatePublicKey = JoinPemBlocks(certPem, chainPem),
            CertificatePrivateKey = JoinPemBlocks(keyPem),
            Repeatable = false,
        });
        if (string.IsNullOrEmpty(resp.CertificateId))
            throw new InvalidOperationException("Tencent Cloud SSL upload returned no certificate id.");
        return resp.CertificateId!;
    }

    /// <inheritdoc />
    public async Task DeleteAsync(DnsAuthConfig credential, string id, CancellationToken ct = default)
    {
        await Send<DeleteCertificateResponse>(credential, new DeleteCertificateRequest { CertificateId = id, IsCheckResource = false });
    }

    // Joins PEM blocks for the wire: each part is trimmed, CRLF becomes LF and empty parts are
    // dropped, so two trimmed blocks can never end up on the same line (FailedOperation.
    // CertificateParseError otherwise).
    // <param name="blocks">PEM blocks in order.</param>
    // <returns>Blocks joined by single newlines.</returns>
    private static string JoinPemBlocks(params string?[] blocks) =>
        string.Join("\n", blocks
            .Where(b => !string.IsNullOrWhiteSpace(b))
            .Select(b => b!.Replace("\r\n", "\n").Replace("\r", "\n").Trim()));

    // Sends one request: through the recording seam in tests, through the SDK client otherwise.
    // Egress TLS drops surface as SDK exceptions without a business ErrorCode; retry those a few
    // times so a transient network blip does not fail an otherwise valid call.
    private async Task<T> Send<T>(DnsAuthConfig credential, object request)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (_sender != null)
                    return (T)await _sender(request);
                return await SendViaSdkAsync<T>(credential, request);
            }
            catch (Exception e) when (attempt < NetworkRetryAttempts && TencentCloudDnsProvider.IsTransientNetwork(e))
            {
                _logger?.LogWarning("Tencent Cloud {Request} hit a transient network error (attempt {Attempt}/{Max}): {Msg}",
                    request.GetType().Name, attempt, NetworkRetryAttempts, e.Message);
                await RetryDelay(TimeSpan.FromSeconds(NetworkRetrySeconds), CancellationToken.None);
            }
        }
    }

    // One call through the real SDK client; SSL 2.0 is global, so the region is fixed.
    private async Task<T> SendViaSdkAsync<T>(DnsAuthConfig credential, object request)
    {
        var client = new SslClient(
            new Credential { SecretId = credential.AccessKeyId, SecretKey = credential.AccessKeySecret },
            ServiceRegion,
            new ClientProfile { Language = Language.EN_US });
        return request switch
        {
            DescribeCertificatesRequest r => (T)(object)await client.DescribeCertificates(r),
            UploadCertificateRequest r => (T)(object)await client.UploadCertificate(r),
            DeleteCertificateRequest r => (T)(object)await client.DeleteCertificate(r),
            _ => throw new InvalidOperationException($"Unexpected request type {request.GetType().Name}"),
        };
    }
}
