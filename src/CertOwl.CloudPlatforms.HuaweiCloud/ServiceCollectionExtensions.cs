using CertOwl.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace CertOwl.CloudPlatforms.HuaweiCloud;

/// <summary>DI registration for the Huawei Cloud platform library.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Huawei Cloud implementations as normal DI services and as platform registry
    /// entries, so business code resolves them by provider string without touching this registration.
    /// The vendor components are stateless, so a singleton lifetime is safe.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddHuaweiCloudPlatform(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IPlatformRegistry, PlatformRegistry>();
        services.AddSingleton<HuaweiCloudDnsProvider>(sp => new HuaweiCloudDnsProvider(sp.GetRequiredService<ILogger<HuaweiCloudDnsProvider>>()));
        services.AddSingleton<IDnsProvider>(sp => sp.GetRequiredService<HuaweiCloudDnsProvider>());
        services.AddSingleton<IDnsRecordOperator>(sp => sp.GetRequiredService<HuaweiCloudDnsProvider>());
        services.AddSingleton<IProviderComponent>(sp => sp.GetRequiredService<HuaweiCloudDnsProvider>());
        services.AddSingleton<HuaweiCloudScmClient>(_ => new HuaweiCloudScmClient());
        services.AddSingleton<IScmClient>(sp => sp.GetRequiredService<HuaweiCloudScmClient>());
        services.AddSingleton<IProviderComponent>(sp => sp.GetRequiredService<HuaweiCloudScmClient>());
        services.AddSingleton<HuaweiCloudCdnClient>(_ => new HuaweiCloudCdnClient());
        services.AddSingleton<ICdnClient>(sp => sp.GetRequiredService<HuaweiCloudCdnClient>());
        services.AddSingleton<IProviderComponent>(sp => sp.GetRequiredService<HuaweiCloudCdnClient>());
        return services;
    }
}
