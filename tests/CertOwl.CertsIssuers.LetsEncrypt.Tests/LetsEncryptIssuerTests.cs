using Certes;
using CertOwl.Core.Abstractions;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace CertOwl.CertsIssuers.LetsEncrypt.Tests;

/// <summary>CI13-003/CI13-004: both Let's Encrypt implementations pin their own ACME directory and provider string, and join the platform registry through the DI extension.</summary>
public class LetsEncryptIssuerTests : System.IDisposable
{
    private readonly string _testDir;

    public LetsEncryptIssuerTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "certowl-le-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_testDir, true); } catch { }
    }

    [Fact]
    public void Factory_Creates_BothImplementations()
    {
        var prod = LetsEncryptFactory.CreateProductionIssuer();
        var test = LetsEncryptFactory.CreateTestIssuer();
        Assert.IsType<LetsEncryptProductionIssuer>(prod);
        Assert.IsType<LetsEncryptTestIssuer>(test);
        Assert.Equal(LetsEncryptIssuerIds.Production, prod.ProviderType);
        Assert.Equal(LetsEncryptIssuerIds.Test, test.ProviderType);
    }

    [Fact]
    public void DiExtension_BothIssuers_JoinTheRegistry()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddLetsEncryptIssuers();
        using var sp = services.BuildServiceProvider();
        var registry = sp.GetRequiredService<IPlatformRegistry>();
        Assert.Equal(new[] { LetsEncryptIssuerIds.Production, LetsEncryptIssuerIds.Test }, registry.Providers<IIssuer>());
        Assert.True(registry.TryGet<IIssuer>(LetsEncryptIssuerIds.Production, out var prod));
        Assert.IsType<LetsEncryptProductionIssuer>(prod);
        Assert.True(registry.TryGet<IIssuer>(LetsEncryptIssuerIds.Test, out var test));
        Assert.IsType<LetsEncryptTestIssuer>(test);
        Assert.False(registry.TryGet<IIssuer>("unknown-issuer", out _));
    }

    [Fact]
    public void LoadOrCreateAccountKey_Idempotent()
    {
        var keyPath = Path.Combine(_testDir, "account.key");

        var key1 = CertesIssuerBase.LoadOrCreateAccountKey(keyPath);
        var content1 = File.ReadAllText(keyPath);
        Assert.StartsWith("-----BEGIN", content1);

        var key2 = CertesIssuerBase.LoadOrCreateAccountKey(keyPath);
        var content2 = File.ReadAllText(keyPath);
        Assert.Equal(content1, content2);
        Assert.Equal(key1.ToPem(), key2.ToPem());
    }
}
