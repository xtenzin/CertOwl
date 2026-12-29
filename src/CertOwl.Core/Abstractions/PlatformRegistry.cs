namespace CertOwl.Core.Abstractions;

/// <summary>Default <see cref="IPlatformRegistry"/>: a snapshot of the components registered at construction.</summary>
public sealed class PlatformRegistry : IPlatformRegistry
{
    private readonly IReadOnlyList<IProviderComponent> _components;

    /// <summary>Constructor.</summary>
    /// <param name="components">All registered provider components, however they were produced.</param>
    public PlatformRegistry(IEnumerable<IProviderComponent> components)
    {
        _components = components.ToList();
    }

    /// <inheritdoc />
    public bool TryGet<TCapability>(string providerType, [System.Diagnostics.CodeAnalysis.NotNullWhen(true)] out TCapability? capability)
        where TCapability : class, IProviderComponent
    {
        var match = _components.OfType<TCapability>()
            .FirstOrDefault(c => string.Equals(c.ProviderType, providerType, StringComparison.OrdinalIgnoreCase));
        capability = match;
        return match != null;
    }

    /// <inheritdoc />
    public IReadOnlyList<string> Providers<TCapability>() where TCapability : class, IProviderComponent =>
        _components.OfType<TCapability>().Select(c => c.ProviderType).ToList();
}
