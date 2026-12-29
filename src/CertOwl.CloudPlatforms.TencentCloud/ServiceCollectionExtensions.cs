using CertOwl.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace CertOwl.CloudPlatforms.TencentCloud;

/// <summary>DI registration for the Tencent Cloud platform library.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Tencent Cloud implementations as normal DI services and as platform registry
    /// entries, so business code resolves them by provider string without touching this registration.
    /// The vendor components are stateless, so a singleton lifetime is safe.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddTencentCloudPlatform(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IPlatformRegistry, PlatformRegistry>();
        services.AddSingleton<TencentCloudDnsProvider>(sp => new TencentCloudDnsProvider(sp.GetRequiredService<ILogger<TencentCloudDnsProvider>>()));
        services.AddSingleton<IDnsProvider>(sp => sp.GetRequiredService<TencentCloudDnsProvider>());
        services.AddSingleton<IDnsRecordOperator>(sp => sp.GetRequiredService<TencentCloudDnsProvider>());
        services.AddSingleton<IProviderComponent>(sp => sp.GetRequiredService<TencentCloudDnsProvider>());
        services.AddSingleton<TencentSslScmClient>(_ => new TencentSslScmClient());
        services.AddSingleton<IScmClient>(sp => sp.GetRequiredService<TencentSslScmClient>());
        services.AddSingleton<IProviderComponent>(sp => sp.GetRequiredService<TencentSslScmClient>());
        services.AddSingleton<TencentCdnClient>(_ => new TencentCdnClient());
        services.AddSingleton<ICdnClient>(sp => sp.GetRequiredService<TencentCdnClient>());
        services.AddSingleton<IProviderComponent>(sp => sp.GetRequiredService<TencentCdnClient>());
        return services;
    }
}
