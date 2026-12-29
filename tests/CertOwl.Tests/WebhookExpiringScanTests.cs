using System.Net.Sockets;
using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CertOwl.Tests;

/// <summary>
/// R3 (CI15-004, rule 43): the expiring-soon tier scan — one CERT_EXPIRING per certificate per
/// tier, tiers escalate as the expiry approaches, and expired or non-live certificates are never
/// announced. The jobs are read straight off the notifier's internal queue.
/// </summary>
public class WebhookExpiringScanTests : IDisposable
{
    private readonly TestSqliteDatabase _sqlite = new();
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly ServiceProvider _provider;
    private readonly WebhookNotifier _notifier;
    private DateTime _now = new(2026, 12, 29, 12, 0, 0, DateTimeKind.Utc);

    public WebhookExpiringScanTests()
    {
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_sqlite.ConnString).Options;
        using (var db = new AppDbContext(_options)) db.Database.EnsureCreated();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_sqlite.ConnString));
        _provider = services.BuildServiceProvider();
        // The injectable clock pins "now", so the tier arithmetic is fully deterministic.
        _notifier = new WebhookNotifier(_provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<WebhookNotifier>.Instance, () => _now);
    }

    private List<WebhookJob> Drain()
    {
        var jobs = new List<WebhookJob>();
        while (_notifier.Queue.Reader.TryRead(out var job)) jobs.Add(job);
        return jobs;
    }

    private async Task<int> SeedCertAsync(string status, DateTime expiresAt, int domainId = 42)
    {
        using var db = new AppDbContext(_options);
        var cert = new Certificate
        {
            DomainId = domainId,
            DomainName = "x.example.com",
            Type = "Single",
            Issuer = "Let's Encrypt",
            CertPath = "/certs/x",
            FullchainPem = "cert",
            KeyPem = "key",
            IssuedAt = _now.AddDays(-90),
            ExpiresAt = expiresAt,
            Status = status,
        };
        db.Certificates.Add(cert);
        await db.SaveChangesAsync();
        return cert.Id;
    }

    private async Task SetExpiryAsync(int certId, DateTime expiresAt)
    {
        using var db = new AppDbContext(_options);
        var cert = await db.Certificates.SingleAsync(c => c.Id == certId);
        cert.ExpiresAt = expiresAt;
        cert.UpdatedAt = _now;
        await db.SaveChangesAsync();
    }

    [Fact]
    public async Task Scan_AnnouncesEachTightestTierOnce()
    {
        var certId = await SeedCertAsync("Issued", _now.AddDays(20));

        await _notifier.ScanCertExpiringAsync();
        var job = Assert.Single(Drain());
        Assert.Equal(WebhookEventType.CertExpiring, job.Event);
        Assert.Equal("domain", job.TargetType);
        Assert.Equal(42, job.TargetId); // the target is the domain, per CI15-010
        Assert.Equal(20, job.Data["days_left"]);

        await _notifier.ScanCertExpiringAsync();
        Assert.Empty(Drain()); // the same tier is never announced twice

        await SetExpiryAsync(certId, _now.AddDays(10)); // enters the 14-day tier
        await _notifier.ScanCertExpiringAsync();
        job = Assert.Single(Drain());
        Assert.Equal(10, job.Data["days_left"]);

        await SetExpiryAsync(certId, _now.AddDays(5)); // enters the 7-day tier
        await _notifier.ScanCertExpiringAsync();
        job = Assert.Single(Drain());
        Assert.Equal(5, job.Data["days_left"]);

        await SetExpiryAsync(certId, _now.AddDays(1)); // still inside the 7-day tier
        await _notifier.ScanCertExpiringAsync();
        Assert.Empty(Drain());

        await SetExpiryAsync(certId, _now.AddDays(-1)); // expired: no longer "expiring soon"
        await _notifier.ScanCertExpiringAsync();
        Assert.Empty(Drain());
    }

    [Fact]
    public async Task Scan_UsesTheStoredThresholds()
    {
        using (var db = new AppDbContext(_options))
        {
            db.AppSettings.Add(new AppSetting { Key = SettingKeys.CertExpiringThresholds, Value = "60,30,10", UpdatedAt = _now });
            await db.SaveChangesAsync();
        }
        await SeedCertAsync("Issued", _now.AddDays(50));
        await _notifier.ScanCertExpiringAsync();
        var job = Assert.Single(Drain());
        Assert.Equal(50, job.Data["days_left"]);
    }

    [Fact]
    public async Task Scan_SkipsCertificatesThatAreNotLive()
    {
        await SeedCertAsync("Expired", _now.AddDays(5));
        await SeedCertAsync("Renewing", _now.AddDays(5));
        await _notifier.ScanCertExpiringAsync();
        Assert.Empty(Drain());
    }

    [Fact]
    public async Task Scan_DropsStateOfDeletedCertificates()
    {
        var certId = await SeedCertAsync("Issued", _now.AddDays(20));
        await _notifier.ScanCertExpiringAsync();
        Assert.NotEmpty(Drain());

        using (var db = new AppDbContext(_options))
        {
            var cert = await db.Certificates.SingleAsync(c => c.Id == certId);
            db.Certificates.Remove(cert);
            await db.SaveChangesAsync();
        }
        await _notifier.ScanCertExpiringAsync(); // must not throw; the orphan state goes away
        using var check = new AppDbContext(_options);
        Assert.False(await check.AppSettings.AnyAsync(s => s.Key.StartsWith(SettingKeys.CertExpiringNotifiedPrefix)));
    }

    public void Dispose()
    {
        _provider.Dispose();
        _sqlite.Dispose();
    }
}
