using CertOwl.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace CertOwl.CloudPlatforms.Aliyun;

/// <summary>DI registration for the Alibaba Cloud platform library.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers the Alibaba Cloud implementations as normal DI services and as platform registry
    /// entries, so business code resolves them by provider string without touching this registration.
    /// The vendor components are stateless, so a singleton lifetime is safe.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddAliyunCloudPlatform(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IPlatformRegistry, PlatformRegistry>();
        services.AddSingleton<AliyunDnsProvider>(sp => new AliyunDnsProvider(sp.GetRequiredService<ILogger<AliyunDnsProvider>>()));
        services.AddSingleton<IDnsProvider>(sp => sp.GetRequiredService<AliyunDnsProvider>());
        services.AddSingleton<IDnsRecordOperator>(sp => sp.GetRequiredService<AliyunDnsProvider>());
        services.AddSingleton<IProviderComponent>(sp => sp.GetRequiredService<AliyunDnsProvider>());
        services.AddSingleton<AliyunCasScmClient>(_ => new AliyunCasScmClient());
        services.AddSingleton<IScmClient>(sp => sp.GetRequiredService<AliyunCasScmClient>());
        services.AddSingleton<IProviderComponent>(sp => sp.GetRequiredService<AliyunCasScmClient>());
        services.AddSingleton<AliyunCdnClient>(_ => new AliyunCdnClient());
        services.AddSingleton<ICdnClient>(sp => sp.GetRequiredService<AliyunCdnClient>());
        services.AddSingleton<IProviderComponent>(sp => sp.GetRequiredService<AliyunCdnClient>());
        return services;
    }
}
