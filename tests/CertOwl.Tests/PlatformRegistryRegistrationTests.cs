using CertOwl.CertsIssuers.LetsEncrypt;
using CertOwl.CloudPlatforms.Aliyun;
using CertOwl.CloudPlatforms.HuaweiCloud;
using CertOwl.CloudPlatforms.TencentCloud;
using CertOwl.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CertOwl.Tests;

/// <summary>
/// Multi-library coexistence regression: every platform library contributes its components
/// through its own Add extension. When the marker registrations resolved capabilities through
/// the shared interfaces, the last registered library won and every registry entry collapsed
/// to its components; each provider string must still resolve to its own library's instance.
/// </summary>
public class PlatformRegistryRegistrationTests
{
    private static ServiceProvider BuildAll()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddAliyunCloudPlatform();
        services.AddTencentCloudPlatform();
        services.AddHuaweiCloudPlatform();
        services.AddLetsEncryptIssuers();
        return services.BuildServiceProvider();
    }

    [Fact]
    public void DnsProviders_EachLibrary_ResolvesItsOwnInstance()
    {
        using var sp = BuildAll();
        var registry = sp.GetRequiredService<IPlatformRegistry>();

        // Before the marker fix every IProviderComponent entry was the last library's instance,
        // so "aliyun"/"tencentcloud" resolved to nothing; each string must find its own component.
        foreach (var key in new[] { "aliyun", "tencentcloud", "huaweicloud" })
        {
            Assert.True(registry.TryGet<IDnsProvider>(key, out var provider), key);
            Assert.Equal(key, provider.ProviderType);
        }

        // One shared instance per library, reused across the capability views of that library.
        Assert.True(registry.TryGet<IDnsProvider>("aliyun", out var ali1));
        Assert.True(registry.TryGet<IDnsRecordOperator>("aliyun", out var aliOp));
        Assert.Same(ali1, aliOp);
    }

    [Fact]
    public void ScmAndCdn_EveryLibrary_ResolvesByProviderString()
    {
        using var sp = BuildAll();
        var registry = sp.GetRequiredService<IPlatformRegistry>();

        Assert.True(registry.TryGet<IScmClient>("aliyun", out var scmAli));
        Assert.Equal("aliyun", scmAli.ProviderType);
        Assert.True(registry.TryGet<IScmClient>("tencentcloud", out var scmTc));
        Assert.Equal("tencentcloud", scmTc.ProviderType);
        Assert.True(registry.TryGet<IScmClient>("huaweicloud", out var scmHw));
        Assert.Equal("huaweicloud", scmHw.ProviderType);

        Assert.True(registry.TryGet<ICdnClient>("aliyun", out var cdnAli));
        Assert.Equal("aliyun", cdnAli.ProviderType);
        Assert.True(registry.TryGet<ICdnClient>("tencentcloud", out var cdnTc));
        Assert.Equal("tencentcloud", cdnTc.ProviderType);
        Assert.True(registry.TryGet<ICdnClient>("huaweicloud", out var cdnHw));
        Assert.Equal("huaweicloud", cdnHw.ProviderType);
    }

    [Fact]
    public void Issuers_BothDirectories_JoinAlongsideTheCloudLibraries()
    {
        using var sp = BuildAll();
        var registry = sp.GetRequiredService<IPlatformRegistry>();

        Assert.Equal(new[] { LetsEncryptIssuerIds.Production, LetsEncryptIssuerIds.Test }, registry.Providers<IIssuer>());
        Assert.True(registry.TryGet<IIssuer>(LetsEncryptIssuerIds.Production, out var prod));
        Assert.Equal(LetsEncryptIssuerIds.Production, prod.ProviderType);
        Assert.True(registry.TryGet<IIssuer>(LetsEncryptIssuerIds.Test, out var test));
        Assert.Equal(LetsEncryptIssuerIds.Test, test.ProviderType);
        Assert.False(registry.TryGet<IIssuer>("letsencrypt", out _));
    }
}
