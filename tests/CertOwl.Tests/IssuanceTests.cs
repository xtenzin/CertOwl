using System.Security.Cryptography;
using System.Security.Cryptography.X509Certificates;
using Certes;
using CertOwl.CloudPlatforms.HuaweiCloud;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CertOwl.Tests;

/// <summary>Unit tests for the issuance core (phase 1 skeleton + helper methods).</summary>
public class IssuanceTests : System.IDisposable
{
    private readonly string _testDir;

    public IssuanceTests()
    {
        _testDir = Path.Combine(Path.GetTempPath(), "certowl-n1-test-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(_testDir);
    }

    public void Dispose()
    {
        try { Directory.Delete(_testDir, true); } catch { }
    }

    private IssuanceService CreateIssuanceService(IIssuer? issuer = null, IEnumerable<IDnsProvider>? providers = null)
    {
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string>
            {
                ["Issuance:CertDirRoot"] = _testDir,
                ["Issuance:Staging"] = "false",
                ["Issuance:AccountKeyPath"] = Path.Combine(_testDir, "account.key"),
                ["Issuance:DnsPropagationSeconds"] = "5"
            })
            .Build();

        var logger = NullLogger<IssuanceService>.Instance;
        return new IssuanceService(logger, config, issuer ?? new FakeIssuer(), new PlatformRegistry(providers ?? Enumerable.Empty<IDnsProvider>()));
    }

    #region Fake implementations

    private sealed class FakeIssuer : IIssuer
    {
        public IssueRequest? LastRequest { get; private set; }
        public bool ThrowNotImplemented { get; set; }
        public IssueOutcome Outcome { get; set; } = new IssueOutcome(true, null, "fake-fullchain", "fake-key");

        public Task<IssueOutcome> IssueAsync(IssueRequest request, CancellationToken ct = default)
        {
            if (ThrowNotImplemented)
                throw new NotImplementedException();
            LastRequest = request;
            return Task.FromResult(Outcome);
        }
    }

    private sealed class FakeDnsProvider : IDnsProvider
    {
        public string ProviderType => "huaweicloud";
        public Task AddTxtAsync(string domain, string recordName, string value, DnsAuthConfig credential, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task RemoveTxtAsync(string domain, string recordName, string value, DnsAuthConfig credential, CancellationToken ct = default)
            => Task.CompletedTask;
        public Task<DnsCheckReport> CheckCredentialAsync(DnsAuthConfig credential, CancellationToken ct = default)
            => Task.FromResult(new DnsCheckReport(string.Empty, new[] { new DnsCheckStep(DnsCheckCodes.StepAkAuth, DnsCheckStatus.Passed) }));
        public Task<DnsCheckReport> CheckDomainAsync(string domain, DnsAuthConfig credential, CancellationToken ct = default)
            => Task.FromResult(new DnsCheckReport(string.Empty, new[] { new DnsCheckStep(DnsCheckCodes.StepZoneFind, DnsCheckStatus.Passed) }));
    }

    #endregion

    #region T1: GetTxtValue known vectors

    [Fact]
    public void T1_GetTxtValue_KnownVector()
    {
        var result = IssuanceService.GetTxtValue("abc");
        Assert.Equal("ungWv48Bz-pBQUDeXa4iI7ADYaOWF3qctBD_YfIAFa0", result);
    }

    #endregion

    #region T2: domain helper methods

    [Fact]
    public void T2_DomainHelpers()
    {
        Assert.Equal("_acme-challenge.example.com", IssuanceService.GetTxtRecordName("*.example.com"));
        Assert.Equal(new[] { "example.com", "*.example.com" }, IssuanceService.GetDnsNames("example.com", "Wildcard").ToArray());
        Assert.Equal(new[] { "www.example.com" }, IssuanceService.GetDnsNames("www.example.com", "Single").ToArray());
    }

    #endregion

    #region T3: SplitFullchain

    [Fact]
    public void T3_SplitFullchain_TwoCerts()
    {
        var cert1 = CreateSelfSignedPem(DateTime.UtcNow.AddDays(30));
        var cert2 = CreateSelfSignedPem(DateTime.UtcNow.AddDays(60));
        var fullchain = cert1 + "\n" + cert2;

        var (certPem, chainPem) = IssuanceService.SplitFullchain(fullchain);
        Assert.Contains("-----BEGIN CERTIFICATE-----", certPem);
        Assert.Contains("-----END CERTIFICATE-----", certPem.Trim());
        Assert.DoesNotContain("-----BEGIN CERTIFICATE-----\n-----END CERTIFICATE-----", certPem.Trim());
        Assert.Contains(cert2, chainPem);
    }

    [Fact]
    public void T3_SplitFullchain_OneCert()
    {
        var cert1 = CreateSelfSignedPem(DateTime.UtcNow.AddDays(30));
        var (certPem, chainPem) = IssuanceService.SplitFullchain(cert1);
        Assert.Equal(cert1.TrimEnd(), certPem);
        Assert.Equal(string.Empty, chainPem);
    }

    private static string CreateSelfSignedPem(DateTime notAfter)
    {
        using var rsa = RSA.Create(2048);
        var req = new CertificateRequest("CN=test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
        using var cert = req.CreateSelfSigned(DateTime.UtcNow, notAfter);
        var certBytes = cert.Export(X509ContentType.Pfx);
        var c = new X509Certificate2(certBytes);
        var pem = "-----BEGIN CERTIFICATE-----\n";
        pem += Convert.ToBase64String(c.Export(X509ContentType.Cert), Base64FormattingOptions.InsertLineBreaks);
        pem += "\n-----END CERTIFICATE-----";
        return pem;
    }

    #endregion

    #region T4: LoadOrCreateAccountKey idempotence

    [Fact]
    public void T4_LoadOrCreateAccountKey_Idempotent()
    {
        var keyPath = Path.Combine(_testDir, "account.key");

        var key1 = CertesIssuer.LoadOrCreateAccountKey(keyPath);
        var content1 = File.ReadAllText(keyPath);
        Assert.StartsWith("-----BEGIN", content1);

        var key2 = CertesIssuer.LoadOrCreateAccountKey(keyPath);
        var content2 = File.ReadAllText(keyPath);
        Assert.Equal(content1, content2);
        Assert.Equal(key1.ToPem(), key2.ToPem());
    }

    #endregion

    #region T5: IssueAsync success (fake returns the full certificate)

    [Fact]
    public async Task T5_IssueAsync_Success_WritesFiles()
    {
        var issuer = new FakeIssuer();
        var cert1 = CreateSelfSignedPem(DateTime.UtcNow.AddDays(30));
        var cert2 = CreateSelfSignedPem(DateTime.UtcNow.AddDays(60));
        var fullchain = cert1 + "\n" + cert2;
        issuer.Outcome = new IssueOutcome(true, null, fullchain, "fake-key-pem", DateTime.UtcNow.AddDays(90));

        var providers = new IDnsProvider[] { new FakeDnsProvider() };
        var svc = CreateIssuanceService(issuer, providers);
        var domain = new Domain { Name = "example.com", Type = "Single" };
        var dnsConfig = new DnsAuthConfig { ProviderType = "huaweicloud" };

        var result = await svc.IssueAsync(domain, dnsConfig);

        Assert.True(result.Success);
        var dir = svc.GetCertDir("example.com");
        Assert.True(File.Exists(Path.Combine(dir, "cert.pem")));
        Assert.True(File.Exists(Path.Combine(dir, "chain.pem")));
        Assert.True(File.Exists(Path.Combine(dir, "fullchain.pem")));
        Assert.True(File.Exists(Path.Combine(dir, "key.pem")));
        Assert.NotEmpty(File.ReadAllText(Path.Combine(dir, "cert.pem")));
        Assert.NotEmpty(File.ReadAllText(Path.Combine(dir, "chain.pem")));
        Assert.NotEmpty(File.ReadAllText(Path.Combine(dir, "fullchain.pem")));
        Assert.NotEmpty(File.ReadAllText(Path.Combine(dir, "key.pem")));
    }

    #endregion

    #region T6: IssueAsync verifies the IssueRequest contents

    [Fact]
    public async Task T6_IssueAsync_RequestsCorrectFields()
    {
        var issuer = new FakeIssuer();
        issuer.Outcome = new IssueOutcome(true, null, "fake-fullchain", "fake-key");

        var providers = new IDnsProvider[] { new FakeDnsProvider() };
        var svc = CreateIssuanceService(issuer, providers);
        var domain = new Domain { Name = "example.com", Type = "Wildcard" };
        var dnsConfig = new DnsAuthConfig
        {
            ProviderType = "huaweicloud",
            AccessKeyId = "test-ak",
            AccessKeySecret = "test-sk"
        };

        await svc.IssueAsync(domain, dnsConfig);

        var req = issuer.LastRequest;
        Assert.NotNull(req);
        Assert.Equal(new[] { "example.com", "*.example.com" }, req.DnsNames.ToArray());
        Assert.Equal("certowl@example.com", req.ContactEmail);
        Assert.False(req.UseStagingCa);
        Assert.Equal(5, req.DnsPropagationSeconds);
        Assert.Equal(dnsConfig, req.DnsCredential);
        Assert.IsType<FakeDnsProvider>(req.DnsProvider);
        Assert.Equal("huaweicloud", req.DnsProvider.ProviderType);
    }

    #endregion

    #region T6b: explicit ContactEmail overrides the generated value

    [Theory]
    [InlineData("user@custom.io", "user@custom.io")]   // valid email
    [InlineData("", "certowl@example.com")]            // empty string → generated
    [InlineData("   ", "certowl@example.com")]         // whitespace only → generated
    [InlineData("-", "certowl@example.com")]           // placeholder → generated
    [InlineData(null, "certowl@example.com")]          // null → generated
    public void T6b_ResolveEmail_Variants(string? input, string expected)
    {
        var domain = new Domain { Name = "example.com", ContactEmail = input };
        Assert.Equal(expected, IssuanceService.ResolveEmail(domain));
    }

    [Fact]
    public void T6b_ResolveEmail_Wildcard_BaseDomain()
    {
        var domain = new Domain { Name = "*.test.example.com" };
        Assert.Equal("certowl@test.example.com", IssuanceService.ResolveEmail(domain));
    }

    #endregion

    #region T7: unsupported DNS provider

    [Fact]
    public async Task T7_UnsupportedProvider_ReturnsFailure()
    {
        var svc = CreateIssuanceService();

        var domain = new Domain { Name = "example.com", Type = "Single" };
        var dnsConfig = new DnsAuthConfig { ProviderType = "tencentcloud" };

        var result = await svc.IssueAsync(domain, dnsConfig);

        Assert.False(result.Success);
        Assert.Contains("Unsupported DNS provider", result.Message);
    }

    #endregion

    #region T8: fake CA returns failure

    [Fact]
    public async Task T8_FakeCaError_ReturnsFailureNoFiles()
    {
        var issuer = new FakeIssuer();
        issuer.Outcome = new IssueOutcome(false, "simulated CA error");

        var svc = CreateIssuanceService(issuer);
        var domain = new Domain { Name = "example.com", Type = "Single" };
        var dnsConfig = new DnsAuthConfig { ProviderType = "huaweicloud" };
        var testCertDir = Path.Combine(_testDir, "certowl-t8");
        // Override config so cert dir is predictable
        var config = new ConfigurationBuilder()
            .AddInMemoryCollection(new Dictionary<string, string>
            {
                ["Issuance:CertDirRoot"] = testCertDir
            })
            .Build();

        var logger = NullLogger<IssuanceService>.Instance;
        var svc2 = new IssuanceService(logger, config, issuer, new PlatformRegistry(new IDnsProvider[] { new FakeDnsProvider() }));

        var result = await svc2.IssueAsync(domain, dnsConfig);

        Assert.False(result.Success);
        Assert.StartsWith("[RCODE:ISSUANCE_FAILED]", result.Message);
        Assert.Contains("simulated CA error", result.Message);
        Assert.False(Directory.Exists(testCertDir));
    }

    #endregion

    #region Full-chain test fixture

    private sealed class FullChainFixture : System.IAsyncDisposable
    {
        private readonly TestSqliteDatabase _sqlite = new();
        public readonly WebApplication App;
        public readonly AppDbContext Db;
        public readonly string TestDir;

        public FullChainFixture()
        {
            TestDir = Path.Combine(Path.GetTempPath(), "certowl-fullchain-" + Guid.NewGuid().ToString("N"));
            Directory.CreateDirectory(TestDir);

            var builder = WebApplication.CreateBuilder(new WebApplicationOptions
            {
                Args = Array.Empty<string>(),
                ContentRootPath = AppContext.BaseDirectory,
                ApplicationName = "CertOwl"
            });

            builder.Configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["ApiKey:Keys"] = "test-key",
                ["Issuance:CertDirRoot"] = TestDir,
                ["Issuance:Staging"] = "false",
                ["Issuance:AccountKeyPath"] = Path.Combine(TestDir, "account.key"),
                ["Issuance:DnsPropagationSeconds"] = "5",
                ["Security:CredentialKey"] = TestCredentialKey.Base64
            });

            builder.Services.AddDbContext<AppDbContext>(options =>
                options.UseSqlite(_sqlite.ConnString));

            builder.Services.AddControllers()
            .AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower);
            builder.Services.AddUnifiedApiErrors();
            builder.Services.AddSingleton<ISecretCipher, SecretCipher>();
            builder.Services.AddScoped<IIssuer, FakeFullChainIssuer>();
            builder.Services.AddScoped<IDnsProvider, FakeDnsProvider>();
            builder.Services.AddScoped<IssuanceService>();
            builder.Services.AddScoped<CertificateService>();
            builder.Services.AddScoped<IScmClient, HuaweiCloudScmClient>();
            builder.Services.AddScoped<IPlatformRegistry>(sp => new PlatformRegistry(new IProviderComponent[] {
                sp.GetRequiredService<IScmClient>(),
                sp.GetRequiredService<IDnsProvider>(),
            }));
            builder.Services.AddScoped<CertificateSyncService>();

            App = builder.Build();

            // Migrate and create the database on startup (follows the SqliteBootstrapTests S1-S3 pattern)
            using (var scope = App.Services.CreateScope())
            {
                var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
                dbContext.Database.Migrate();
            }

            Db = App.Services.GetRequiredService<AppDbContext>();
        }

        public ValueTask DisposeAsync()
        {
            _sqlite.Dispose();
            return App?.DisposeAsync() ?? ValueTask.CompletedTask;
        }
    }

    private sealed class FakeFullChainIssuer : IIssuer
    {
        private static readonly string _cert1 = GenerateOneCert(DateTime.UtcNow.AddDays(30));
        private static readonly string _cert2 = GenerateOneCert(DateTime.UtcNow.AddDays(60));
        private static readonly string _fullchain = _cert1 + "\n" + _cert2;
        private static readonly string _keyPem = "-----BEGIN PRIVATE KEY-----\ntest-key-pem\n-----END PRIVATE KEY-----";

        public IssueRequest? LastRequest { get; private set; }

        public Task<IssueOutcome> IssueAsync(IssueRequest request, CancellationToken ct = default)
        {
            LastRequest = request;
            return Task.FromResult(new IssueOutcome(true, null, _fullchain, _keyPem, DateTime.UtcNow.AddDays(90)));
        }

        private static string GenerateOneCert(DateTime notAfter)
        {
            using var rsa = RSA.Create(2048);
            var req = new CertificateRequest("CN=test", rsa, HashAlgorithmName.SHA256, RSASignaturePadding.Pkcs1);
            using var cert = req.CreateSelfSigned(DateTime.UtcNow, notAfter);
            var c = new X509Certificate2(cert.Export(X509ContentType.Pfx));
            var pem = "-----BEGIN CERTIFICATE-----\n";
            pem += Convert.ToBase64String(c.Export(X509ContentType.Cert), Base64FormattingOptions.InsertLineBreaks);
            pem += "\n-----END CERTIFICATE-----";
            return pem;
        }
    }

    #endregion

    #region T9: CertificateService single-domain full chain

    [Fact]
    public async Task T9_CertificateService_SingleDomain_FullChain()
    {
        await using var fixture = new FullChainFixture();
        var certService = fixture.App.Services.GetRequiredService<CertificateService>();
        var issuanceService = fixture.App.Services.GetRequiredService<IssuanceService>();

        var dnsConfig = new DnsAuthConfig
        {
            ProviderType = "huaweicloud",
            AccessKeyId = "test-ak",
            AccessKeySecret = TestCredentialKey.Cipher.Encrypt("test-sk")
        };
        fixture.Db.DnsAuthConfigs.Add(dnsConfig);
        await fixture.Db.SaveChangesAsync();

        var domain = new Domain
        {
            Name = "crt.example.org",
            Type = "Single",
            DnsAuthConfigId = dnsConfig.Id,
            Status = "Pending"
        };
        fixture.Db.Domains.Add(domain);
        await fixture.Db.SaveChangesAsync();

        var result = await certService.IssueCertificateAsync(domain.Id);

        Assert.True(result.Success);
        var cert = await fixture.Db.Certificates.FirstAsync(c => c.DomainId == domain.Id);
        Assert.Equal(issuanceService.GetCertDir("crt.example.org"), cert.CertPath);
        Assert.Contains("-----BEGIN CERTIFICATE-----", cert.FullchainPem);
        Assert.True(fixture.Db.Domains.First(d => d.Id == domain.Id).Status == "Issued");
    }

    #endregion

    #region T10: CertificateService wildcard full chain

    [Fact]
    public async Task T10_CertificateService_Wildcard_FullChain()
    {
        await using var fixture = new FullChainFixture();
        var certService = fixture.App.Services.GetRequiredService<CertificateService>();
        var issuanceService = fixture.App.Services.GetRequiredService<IssuanceService>();

        var dnsConfig = new DnsAuthConfig
        {
            ProviderType = "huaweicloud",
            AccessKeyId = "test-ak",
            AccessKeySecret = TestCredentialKey.Cipher.Encrypt("test-sk")
        };
        fixture.Db.DnsAuthConfigs.Add(dnsConfig);
        await fixture.Db.SaveChangesAsync();

        var domain = new Domain
        {
            Name = "*.crt2.example.org",
            Type = "Wildcard",
            DnsAuthConfigId = dnsConfig.Id,
            Status = "Pending"
        };
        fixture.Db.Domains.Add(domain);
        await fixture.Db.SaveChangesAsync();

        var result = await certService.IssueCertificateAsync(domain.Id);

        Assert.True(result.Success);
        var cert = await fixture.Db.Certificates.FirstAsync(c => c.DomainId == domain.Id);
        Assert.DoesNotContain("*", cert.CertPath);
        Assert.Equal(issuanceService.GetCertDir("*.crt2.example.org"), cert.CertPath);
        var fullchainPath = Path.Combine(cert.CertPath, "fullchain.pem");
        Assert.True(File.Exists(fullchainPath));
    }

    #endregion
}
