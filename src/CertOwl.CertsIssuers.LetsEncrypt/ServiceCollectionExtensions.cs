using CertOwl.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using Microsoft.Extensions.Logging;

namespace CertOwl.CertsIssuers.LetsEncrypt;

/// <summary>DI registration for the Let's Encrypt issuer library.</summary>
public static class ServiceCollectionExtensions
{
    /// <summary>
    /// Registers both Let's Encrypt issuer implementations and their registry entries, so the
    /// orchestration layer resolves an issuer by the domain's issuer string without touching
    /// this registration (CI13-004). The issuers are stateless, so a singleton lifetime is safe.
    /// </summary>
    /// <param name="services">The service collection.</param>
    /// <returns>The same service collection, for chaining.</returns>
    public static IServiceCollection AddLetsEncryptIssuers(this IServiceCollection services)
    {
        ArgumentNullException.ThrowIfNull(services);
        services.TryAddSingleton<IPlatformRegistry, PlatformRegistry>();
        services.AddSingleton<LetsEncryptProductionIssuer>(sp => new LetsEncryptProductionIssuer(sp.GetRequiredService<ILogger<LetsEncryptProductionIssuer>>()));
        services.AddSingleton<IIssuer>(sp => sp.GetRequiredService<LetsEncryptProductionIssuer>());
        services.AddSingleton<IProviderComponent>(sp => sp.GetRequiredService<LetsEncryptProductionIssuer>());
        services.AddSingleton<LetsEncryptTestIssuer>(sp => new LetsEncryptTestIssuer(sp.GetRequiredService<ILogger<LetsEncryptTestIssuer>>()));
        services.AddSingleton<IIssuer>(sp => sp.GetRequiredService<LetsEncryptTestIssuer>());
        services.AddSingleton<IProviderComponent>(sp => sp.GetRequiredService<LetsEncryptTestIssuer>());
        return services;
    }
}
