namespace CertOwl.Core.Abstractions;

/// <summary>
/// Marker for a capability component bound to a cloud provider. The provider-bound abstractions
/// (DNS provider, record operator, SCM client, CDN client) all carry a ProviderType, so the
/// platform registry can key them by provider string (CI13-002).
/// </summary>
public interface IProviderComponent
{
    /// <summary>The provider type this component serves, e.g. huaweicloud.</summary>
    string ProviderType { get; }
}
