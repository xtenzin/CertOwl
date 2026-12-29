using CertOwl.Core;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using Microsoft.Extensions.Logging;
using TencentCloud.Cdn.V20180606;
using TencentCloud.Cdn.V20180606.Models;
using TencentCloud.Common;
using TencentCloud.Common.Profile;

namespace CertOwl.CloudPlatforms.TencentCloud;

/// <summary>
/// Tencent Cloud CDN client on the official SDK (TencentCloudSDK.Cdn, API version 2018-06-06).
/// Request and response shapes verified against SDK 3.0.1500 by reflection. CDN is a global
/// product addressed through one region (ap-guangzhou): the credential's Region field is not used.
/// Discovery: DescribeDomains lists every accelerated domain with its run status
/// (online / offline / configuring ...); the HTTPS switch comes from DescribeDomainsConfig
/// (Https.Switch on/off) — domains with the switch off are enabled and bound by the update call,
/// so the console switch is never a prerequisite.
/// Binding: Tencent Cloud has no "set HTTPS certificate" call — UpdateDomainConfig is the only
/// write path and sending a partial config resets omitted sections, so the binding is a
/// read-modify-write: DescribeDomainsConfig returns the domain's full config, the Https section
/// is patched (Switch=on, CertInfo.CertId = the SSL 2.0 hosted certificate id) and the whole
/// object goes back through UpdateDomainConfig, with Origin and Area echoed to preserve them.
/// ServerCert.CertId officially references the SSL 2.0 hosted certificate, so
/// RequiresHostingCertificate is true — the same hosting-first form as the other two vendors.
/// The RAM (CAM) action prefix for CDN is cdn. Errors surface as TencentCloudSDKException;
/// the shared mapping in <see cref="TencentCloudDnsProvider.DescribeError"/> applies.
/// </summary>
internal class TencentCdnClient : ICdnClient
{
    private const string ServiceRegion = "ap-guangzhou";

    // Transient egress failures (TLS drops) are retried a bounded number of times,
    // matching TencentCloudDnsProvider: one blip must not fail an otherwise valid call.
    private const int NetworkRetryAttempts = 3;
    private const int NetworkRetrySeconds = 2;

    // Test seam for the pause between retries; defaults to the real Task.Delay.
    internal Func<TimeSpan, CancellationToken, Task> RetryDelay { get; set; } = Task.Delay;

    // Which hosts to open in the server's egress firewall.
    internal const string NetEndpoints = "cdn.tencentcloudapi.com";

    // Test seam: receives each request object and returns its response (recording fake).
    internal delegate Task<object> SendHandler(object request);

    private readonly ILogger<TencentCdnClient>? _logger;
    private readonly SendHandler? _sender;

    /// <summary>Constructor.</summary>
    public TencentCdnClient()
    {
    }

    // DI constructor: the logger records transient network retries.
    public TencentCdnClient(ILogger<TencentCdnClient> logger)
    {
        _logger = logger;
    }

    // Test seam: records requests and replays canned responses instead of calling the network.
    internal TencentCdnClient(SendHandler sender)
    {
        _sender = sender;
    }

    /// <inheritdoc />
    public string ProviderType => "tencentcloud";

    /// <inheritdoc />
    public bool RequiresHostingCertificate => true;

    /// <inheritdoc />
    public string? ActionForStep(string step) => step switch
    {
        SyncCodes.StepCdnMatch => "cdn:DescribeDomains",
        SyncCodes.StepCdnHttps => "cdn:UpdateDomainConfig",
        _ => null,
    };

    /// <inheritdoc />
    public (string Code, Dictionary<string, string> Args) DescribeError(Exception e, string? step) =>
        TencentCloudDnsProvider.DescribeError(e, null, ActionForStep(step!), NetEndpoints);

    /// <inheritdoc />
    public async Task<IReadOnlyList<(string Domain, string Status, int HttpsSwitch)>> QueryDomainsAsync(DnsAuthConfig credential, CancellationToken ct = default)
    {
        // status comes from DescribeDomains; the HTTPS switch from DescribeDomainsConfig
        var switches = new Dictionary<string, int>(StringComparer.OrdinalIgnoreCase);
        ulong cfgOffset = 0;
        const ulong cfgSize = 100;
        while (true)
        {
            var cfg = await Send<DescribeDomainsConfigResponse>(credential, new DescribeDomainsConfigRequest { Offset = (long)cfgOffset, Limit = (long)cfgSize });
            var page = cfg.Domains ?? Array.Empty<DetailDomain>();
            foreach (var d in page)
                if (!string.IsNullOrEmpty(d.Domain))
                    switches[d.Domain!] = d.Https?.Switch == "on" ? 1 : 0;
            if ((ulong)page.Length < cfgSize)
                break;
            cfgOffset += cfgSize;
        }
        var hosts = new List<(string, string, int)>();
        long offset = 0;
        const long size = 100;
        while (true)
        {
            var resp = await Send<DescribeDomainsResponse>(credential, new DescribeDomainsRequest { Offset = offset, Limit = size });
            var page = resp.Domains ?? Array.Empty<BriefDomain>();
            foreach (var d in page)
                if (!string.IsNullOrEmpty(d.Domain))
                    hosts.Add((d.Domain!, d.Status ?? string.Empty, switches.TryGetValue(d.Domain!, out var s) ? s : 0));
            if (page.Length < size)
                break;
            offset += size;
        }
        return hosts;
    }

    /// <inheritdoc />
    public async Task<IReadOnlyList<(string Domain, string Status, string Reason)>> UpdateHttpsCertificateAsync(DnsAuthConfig credential, IReadOnlyList<string> hosts, CdnBinding binding, CancellationToken ct = default)
    {
        var results = new List<(string, string, string)>();
        foreach (var host in hosts)
        {
            // read the current full config: UpdateDomainConfig resets omitted sections
            var cfg = await Send<DescribeDomainsConfigResponse>(credential, new DescribeDomainsConfigRequest
            {
                // the config API rejects the filter field name "name" (InvalidParameter.CdnParamError
                // echoes the bad value back); the accepted name for a domain filter is "domain",
                // verified against the live API
                Filters = new[] { new DomainFilter { Name = "domain", Fuzzy = false, Value = new[] { host } } },
                Offset = 0,
                Limit = 1,
            });
            var detail = cfg.Domains?.FirstOrDefault(d => DomainNames.SameName(d.Domain, host));
            if (detail == null)
            {
                results.Add((host, "failed", "domain not found on Tencent Cloud CDN"));
                continue;
            }
            var https = detail.Https ?? new Https();
            https.Switch = "on";
            https.CertInfo = https.CertInfo ?? new ServerCert();
            https.CertInfo.CertId = binding.HostingCertId;
            await Send<UpdateDomainConfigResponse>(credential, new UpdateDomainConfigRequest
            {
                Domain = host,
                Area = detail.Area,
                Origin = detail.Origin,
                Https = https,
            });
            results.Add((host, "success", string.Empty));
        }
        return results;
    }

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

    // One call through the real SDK client; CDN is global, so the region is fixed.
    private async Task<T> SendViaSdkAsync<T>(DnsAuthConfig credential, object request)
    {
        var client = new CdnClient(
            new Credential { SecretId = credential.AccessKeyId, SecretKey = credential.AccessKeySecret },
            ServiceRegion,
            new ClientProfile { Language = Language.EN_US });
        return request switch
        {
            DescribeDomainsRequest r => (T)(object)await client.DescribeDomains(r),
            DescribeDomainsConfigRequest r => (T)(object)await client.DescribeDomainsConfig(r),
            UpdateDomainConfigRequest r => (T)(object)await client.UpdateDomainConfig(r),
            _ => throw new InvalidOperationException($"Unexpected request type {request.GetType().Name}"),
        };
    }
}
