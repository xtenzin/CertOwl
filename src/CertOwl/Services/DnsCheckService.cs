using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;

namespace CertOwl.Services;

/// <summary>
/// Entry point for DNS checks: picks the provider implementation by ProviderType and delegates,
/// stamping only the report code and args. Which calls to make, how to interpret errors and which
/// grant is missing are decided by each provider implementation.
/// </summary>
public class DnsCheckService
{
    private readonly IPlatformRegistry _registry;

    /// <summary>Constructor.</summary>
    /// <param name="registry">Platform registry; resolves the DNS provider by provider type.</param>
    public DnsCheckService(IPlatformRegistry registry)
    {
        _registry = registry;
    }

    /// <summary>Checks a DNS config's AK identity (does not prove DNS operation permissions).</summary>
    /// <param name="config">DNS credential config.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Check report.</returns>
    public async Task<DnsCheckReport> CheckCredentialAsync(DnsAuthConfig config, CancellationToken ct = default)
    {
        var provider = FindProvider(config);
        if (provider == null)
            return Unsupported(DnsCheckCodes.CheckCredential, ConfigArgs(config), config);
        var report = await provider.CheckCredentialAsync(config, ct);
        return report with { Code = DnsCheckCodes.CheckCredential, Args = ConfigArgs(config) };
    }

    /// <summary>Checks DNS operation permissions for a domain: locate the zone, read records, add and delete a test TXT.</summary>
    /// <param name="domain">Domain entity; its DnsAuthConfig must be loaded.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Check report.</returns>
    public async Task<DnsCheckReport> CheckDomainAsync(Domain domain, CancellationToken ct = default)
    {
        var args = new Dictionary<string, string> { ["domain"] = domain.Name };
        var config = domain.DnsAuthConfig;
        if (config == null)
        {
            args["config_name"] = string.Empty;
            return new DnsCheckReport(DnsCheckCodes.CheckDomain, new[]
            {
                new DnsCheckStep(DnsCheckCodes.StepDnsConfig, DnsCheckStatus.Failed),
            }, args);
        }
        MergeConfigArgs(args, config);
        var provider = FindProvider(config);
        if (provider == null)
            return Unsupported(DnsCheckCodes.CheckDomain, args, config);
        var report = await provider.CheckDomainAsync(IssuanceService.GetBaseDomain(domain.Name.Trim()), config, ct);
        return report with { Code = DnsCheckCodes.CheckDomain, Args = args };
    }

    private IDnsProvider? FindProvider(DnsAuthConfig config) =>
        _registry.TryGet<IDnsProvider>(config.ProviderType, out var provider) ? provider : null;

    private static Dictionary<string, string> ConfigArgs(DnsAuthConfig config)
    {
        var args = new Dictionary<string, string>();
        MergeConfigArgs(args, config);
        return args;
    }

    private static void MergeConfigArgs(Dictionary<string, string> args, DnsAuthConfig config)
    {
        args["config_name"] = string.IsNullOrWhiteSpace(config.Name) ? $"#{config.Id}" : config.Name;
        args["provider_key"] = config.ProviderType;
        args["provider"] = DnsProviderRegistry.GetDisplayName(config.ProviderType);
    }

    private static DnsCheckReport Unsupported(string reportCode, Dictionary<string, string> args, DnsAuthConfig config) =>
        new(reportCode, new[]
        {
            new DnsCheckStep(DnsCheckCodes.StepProvider, DnsCheckStatus.Failed, new Dictionary<string, string>
            {
                ["provider_key"] = config.ProviderType,
                ["provider"] = DnsProviderRegistry.GetDisplayName(config.ProviderType),
            }),
        }, args);
}
