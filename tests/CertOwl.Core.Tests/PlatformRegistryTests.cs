using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;

namespace CertOwl.Core.Tests;

/// <summary>Registry behavior: resolve by provider string, case-insensitive, unknown provider resolves to nothing (CI13-002).</summary>
public class PlatformRegistryTests
{
    private record StubComponent(string ProviderType) : IProviderComponent;

    private sealed record DnsStub(string ProviderType) : StubComponent(ProviderType), IDnsProvider
    {
        public Task AddTxtAsync(string domain, string recordName, string value, DnsAuthConfig credential, CancellationToken ct = default) => Task.CompletedTask;
        public Task RemoveTxtAsync(string domain, string recordName, string value, DnsAuthConfig credential, CancellationToken ct = default) => Task.CompletedTask;
        public Task<DnsCheckReport> CheckCredentialAsync(DnsAuthConfig credential, CancellationToken ct = default) => Task.FromResult(new DnsCheckReport("C", Array.Empty<DnsCheckStep>()));
        public Task<DnsCheckReport> CheckDomainAsync(string domain, DnsAuthConfig credential, CancellationToken ct = default) => Task.FromResult(new DnsCheckReport("C", Array.Empty<DnsCheckStep>()));
    }

    private sealed record RecordOpStub(string ProviderType) : StubComponent(ProviderType), IDnsRecordOperator
    {
        public Task<List<DnsRecordRow>> ListRecordsAsync(string domain, string recordName, DnsAuthConfig credential, CancellationToken ct = default) => Task.FromResult(new List<DnsRecordRow>());
        public Task CreateRecordAsync(string domain, string recordName, string type, IReadOnlyList<string> values, DnsAuthConfig credential, string? description = null, CancellationToken ct = default) => Task.CompletedTask;
        public Task UpdateRecordAsync(string domain, string recordName, string type, string recordId, IReadOnlyList<string> values, DnsAuthConfig credential, string? description = null, CancellationToken ct = default) => Task.CompletedTask;
        public Task DeleteRecordAsync(string domain, string recordName, string recordId, DnsAuthConfig credential, CancellationToken ct = default) => Task.CompletedTask;
    }

    [Fact]
    public void TryGet_ResolvesByProviderType_CaseInsensitive()
    {
        var registry = new PlatformRegistry(new IProviderComponent[] { new DnsStub("huaweicloud"), new DnsStub("aliyun") });

        Assert.True(registry.TryGet<IDnsProvider>("huaweicloud", out var hw));
        Assert.Equal("huaweicloud", hw!.ProviderType);
        Assert.True(registry.TryGet<IDnsProvider>("ALIYUN", out var ali));
        Assert.Equal("aliyun", ali!.ProviderType);
    }

    [Fact]
    public void TryGet_UnknownProvider_ResolvesToNothing()
    {
        var registry = new PlatformRegistry(new IProviderComponent[] { new DnsStub("huaweicloud") });

        Assert.False(registry.TryGet<IDnsProvider>("tencentcloud", out var missing));
        Assert.Null(missing);
    }

    [Fact]
    public void TryGet_OtherCapabilityOfSameProvider_ResolvesToNothing()
    {
        // A DNS provider is not a record operator: capabilities are resolved per abstraction.
        var registry = new PlatformRegistry(new IProviderComponent[] { new DnsStub("huaweicloud") });

        Assert.False(registry.TryGet<IDnsRecordOperator>("huaweicloud", out var op));
        Assert.Null(op);
    }

    [Fact]
    public void TryGet_FindsRecordOperatorRegisteredForProvider()
    {
        var registry = new PlatformRegistry(new IProviderComponent[] { new RecordOpStub("tencentcloud") });

        Assert.True(registry.TryGet<IDnsRecordOperator>("tencentcloud", out var op));
        Assert.Equal("tencentcloud", op!.ProviderType);
    }

    [Fact]
    public void Providers_ListsRegistrationOrderPerCapability()
    {
        var registry = new PlatformRegistry(new IProviderComponent[]
        {
            new DnsStub("huaweicloud"),
            new RecordOpStub("huaweicloud"),
            new DnsStub("aliyun"),
        });

        Assert.Equal(new[] { "huaweicloud", "aliyun" }, registry.Providers<IDnsProvider>());
        Assert.Equal(new[] { "huaweicloud" }, registry.Providers<IDnsRecordOperator>());
    }

    [Fact]
    public void TryGet_EmptyRegistry_ResolvesToNothing()
    {
        var registry = new PlatformRegistry(Array.Empty<IProviderComponent>());

        Assert.False(registry.TryGet<IDnsProvider>("huaweicloud", out var missing));
        Assert.Null(missing);
        Assert.Empty(registry.Providers<IDnsProvider>());
    }
}
