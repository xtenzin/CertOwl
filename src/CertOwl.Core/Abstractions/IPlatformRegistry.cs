namespace CertOwl.Core.Abstractions;

/// <summary>
/// Resolves provider-bound capability implementations by provider string (CI13-002). Each
/// platform library registers its implementations through its Add extension; business code asks
/// the registry instead of enumerating every implementation, and an unknown provider simply
/// resolves to nothing so the caller can answer with a clear "platform unsupported" error.
/// </summary>
public interface IPlatformRegistry
{
    /// <summary>Finds the implementation of one capability for one provider.</summary>
    /// <param name="providerType">Provider string from the credential config, e.g. huaweicloud; matched case-insensitively.</param>
    /// <param name="capability">The implementation when the provider has one; null otherwise.</param>
    /// <returns>True when the provider has an implementation for this capability.</returns>
    bool TryGet<TCapability>(string providerType, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out TCapability? capability)
        where TCapability : class, IProviderComponent;

    /// <summary>Lists the providers registered for one capability.</summary>
    /// <typeparam name="TCapability">The capability abstraction.</typeparam>
    /// <returns>Registered provider strings, in registration order.</returns>
    IReadOnlyList<string> Providers<TCapability>() where TCapability : class, IProviderComponent;
}
