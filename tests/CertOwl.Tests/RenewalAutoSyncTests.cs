using System;
using System.Collections.Generic;
using System.IO;
using System.Threading;
using System.Threading.Tasks;
using CertOwl.CloudPlatforms.HuaweiCloud;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CertOwl.Tests;

/// <summary>CI07-004: a successful renewal auto-syncs the certificate to cloud hosting; hosting outcome never changes the renewal result.</summary>
public class RenewalAutoSyncTests : System.IDisposable
{
    private readonly TestSqliteDatabase _sqlite = new();
    private readonly string _certRoot = Path.Combine(Path.GetTempPath(), $"certowl-autosync-{Guid.NewGuid():N}");

    private sealed class FakeIssuer : IIssuer
    {
        public string ProviderType => "faketest";
        public Task<IssueOutcome> IssueAsync(IssueRequest request, CancellationToken ct = default) =>
            Task.FromResult(new IssueOutcome(true, null, "fake-fullchain", "fake-key", DateTime.UtcNow.AddDays(90)));
    }

    private sealed class FakeProvider : IDnsProvider
    {
        public FakeProvider(string providerType) => ProviderType = providerType;
        public string ProviderType { get; }
        public Task AddTxtAsync(string domain, string recordName, string value, DnsAuthConfig credential, CancellationToken ct = default) => Task.CompletedTask;
        public Task RemoveTxtAsync(string domain, string recordName, string value, DnsAuthConfig credential, CancellationToken ct = default) => Task.CompletedTask;
        public Task<DnsCheckReport> CheckCredentialAsync(DnsAuthConfig credential, CancellationToken ct = default) =>
            Task.FromResult(new DnsCheckReport(string.Empty, new[] { new DnsCheckStep(DnsCheckCodes.StepAkAuth, DnsCheckStatus.Passed) }));
        public Task<DnsCheckReport> CheckDomainAsync(string domain, DnsAuthConfig credential, CancellationToken ct = default) =>
            Task.FromResult(new DnsCheckReport(string.Empty, new[] { new DnsCheckStep(DnsCheckCodes.StepZoneFind, DnsCheckStatus.Passed) }));
    }

    private sealed class RecordingScm : IScmClient
    {
        public string ProviderType { get; set; } = "huaweicloud";
        public bool RegionRequired => true;
        public string EffectiveRegion(DnsAuthConfig credential) => credential.Region.Trim();
        public string? ActionForStep(string step) => null;
        public (string Code, Dictionary<string, string> Args) DescribeError(Exception e, string? region, string? step) =>
            HuaweiCloudDnsProvider.DescribeError(e, region, null);

        public int ImportCalls;
        public Exception? ImportThrows { get; set; }
        public Task<IReadOnlyList<(string Id, string Name)>> ListAsync(DnsAuthConfig credential, CancellationToken ct = default) =>
            Task.FromResult((IReadOnlyList<(string Id, string Name)>)new List<(string, string)>());
        public Task<string> ImportAsync(DnsAuthConfig credential, string name, string certPem, string keyPem, string chainPem, CancellationToken ct = default)
        {
            ImportCalls++;
            if (ImportThrows != null) throw ImportThrows;
            return Task.FromResult("id-new");
        }
        public Task DeleteAsync(DnsAuthConfig credential, string id, CancellationToken ct = default) => Task.CompletedTask;
    }

    private (CertificateService Svc, AppDbContext Db, RecordingScm Scm, RecordingWebhookNotifier Notifier) Build(string providerType)
    {
        var options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_sqlite.ConnString).Options;
        var db = new AppDbContext(options);
        db.Database.Migrate();
        var config = new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>
        {
            ["Issuance:CertDirRoot"] = _certRoot,
            ["Issuance:AccountKeyPath"] = Path.Combine(_certRoot, "issuance-account.key"),
        }).Build();
        var scm = new RecordingScm();
        var issuance = new IssuanceService(
            NullLogger<IssuanceService>.Instance, config,
            new PlatformRegistry(new IProviderComponent[] { new FakeIssuer(), new FakeProvider(providerType) }));
        var notifier = new RecordingWebhookNotifier();
        var svc = new CertificateService(
            db, issuance,
            new CertificateSyncService(new PlatformRegistry(new[] { scm }), NullLogger<CertificateSyncService>.Instance),
            TestCredentialKey.Cipher,
            notifier,
            NullLogger<CertificateService>.Instance);
        return (svc, db, scm, notifier);
    }

    private static void Seed(AppDbContext db, string providerType)
    {
        var cfg = new DnsAuthConfig
        {
            Name = "ak",
            ProviderType = providerType,
            AccessKeyId = "ak",
            AccessKeySecret = TestCredentialKey.Cipher.Encrypt("sk"),
            Region = "cn-north-4",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
        db.DnsAuthConfigs.Add(cfg);
        db.SaveChanges(); // autoincrement ids only exist after the insert
        var domain = new Domain
        {
            Name = "autosync.example.com",
            Type = "Single",
            DnsAuthConfigId = cfg.Id,
            Issuer = "faketest",
            Status = "Issued",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
        db.Domains.Add(domain);
        db.SaveChanges();
        db.Certificates.Add(new Certificate
        {
            DomainId = domain.Id,
            DomainName = domain.Name,
            Type = "Single",
            Issuer = "Let's Encrypt",
            CertPath = Path.Combine(Path.GetTempPath(), $"certowl-autosync-stale-{Guid.NewGuid():N}"),
            FullchainPem = "-----BEGIN CERTIFICATE-----\nOLD\n-----END CERTIFICATE-----\n",
            KeyPem = "-----BEGIN PRIVATE KEY-----\nK\n-----END PRIVATE KEY-----\n",
            IssuedAt = DateTime.UtcNow.AddDays(-85),
            ExpiresAt = DateTime.UtcNow.AddDays(5),
            Status = "Issued",
            RenewalCount = 0,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        });
        db.SaveChanges();
    }

    [Fact]
    public async Task Renewal_on_huaweicloud_auto_syncs_to_hosting()
    {
        var (svc, db, scm, _) = Build("huaweicloud");
        Seed(db, "huaweicloud");
        var renewed = await svc.CheckAndRenewExpiringAsync(10);
        Assert.Single(renewed);
        Assert.Equal(1, scm.ImportCalls); // the renewed version went to hosting without any manual click
    }

    [Fact]
    public async Task Renewal_on_other_provider_skips_hosting()
    {
        var (svc, db, scm, _) = Build("aliyun");
        Seed(db, "aliyun");
        var renewed = await svc.CheckAndRenewExpiringAsync(10);
        Assert.Single(renewed);
        Assert.Equal(0, scm.ImportCalls);
    }

    [Fact]
    public async Task Hosting_failure_never_changes_the_renewal_result()
    {
        var (svc, db, scm, _) = Build("huaweicloud");
        scm.ImportThrows = new HttpRequestException("scm endpoint unreachable");
        Seed(db, "huaweicloud");
        var renewed = await svc.CheckAndRenewExpiringAsync(10);
        Assert.Single(renewed); // renewal succeeded; hosting sync failed in the background, best effort
        var cert = await db.Certificates.FindAsync(renewed[0]);
        Assert.Equal("Issued", cert!.Status);
    }

    [Fact]
    public async Task First_issuance_does_not_auto_sync()
    {
        // CI07-004 scopes the auto behaviour to renewals; issuance stays manual
        var (svc, db, scm, _) = Build("huaweicloud");
        Seed(db, "huaweicloud");
        var domain = await db.Domains.FirstAsync();
        var result = await svc.IssueCertificateAsync(domain.Id);
        Assert.True(result.Success);
        Assert.Equal(0, scm.ImportCalls); // issuance never auto-syncs; the certificate page button does
    }


    // R3 (rule 43): the issuance outcome is pushed as a webhook event.
    [Fact]
    public async Task Issuance_emits_cert_issued_webhook()
    {
        var (svc, db, _, notifier) = Build("huaweicloud");
        Seed(db, "huaweicloud");
        var domain = await db.Domains.FirstAsync();
        var result = await svc.IssueCertificateAsync(domain.Id);
        Assert.True(result.Success);
        var job = Assert.Single(notifier.Jobs);
        Assert.Equal(WebhookEventType.CertIssued, job.Event);
        Assert.Equal("domain", job.TargetType);
        Assert.Equal(domain.Id, job.TargetId);
    }

    // R3 (CI15-004): a successful renewal re-arms the expiring-notice tiers of that certificate.
    [Fact]
    public async Task Renewal_emits_cert_renewed_and_clears_notice_state()
    {
        var (svc, db, _, notifier) = Build("huaweicloud");
        Seed(db, "huaweicloud");
        var cert = await db.Certificates.SingleAsync();
        var stateKey = SettingKeys.CertExpiringNotifiedPrefix + cert.Id;
        db.AppSettings.Add(new AppSetting { Key = stateKey, Value = "30", UpdatedAt = DateTime.UtcNow });
        db.SaveChanges();
        var renewed = await svc.CheckAndRenewExpiringAsync(10);
        Assert.Single(renewed);
        Assert.Contains(notifier.Jobs, j => j.Event == WebhookEventType.CertRenewed);
        Assert.False(await db.AppSettings.AnyAsync(s => s.Key == stateKey));
    }

    public void Dispose()
    {
        _sqlite.Dispose();
        try { if (Directory.Exists(_certRoot)) Directory.Delete(_certRoot, true); } catch { /* temp cleanup is best effort */ }
    }
}
