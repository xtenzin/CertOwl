using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CertOwl.Tests;

/// <summary>Scheduled DDNS tests: the clock and the delay are injected, so the per-record
/// schedule (rule 23) is simulated instantly. The fakes are shared from DdnsServiceTests.</summary>
public class DdnsHostedServiceTests : IDisposable
{
    private readonly TestSqliteDatabase _sqlite = new();
    private readonly DdnsServiceTests.FakeIpFetcher _fetcher = new();
    private readonly DdnsServiceTests.FakeRecordOperator _operator = new();
    private readonly DateTime _start = new(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
    private DateTime _now;
    private readonly ServiceProvider _provider;

    public DdnsHostedServiceTests()
    {
        _now = _start;
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_sqlite.ConnString));
        services.AddSingleton<IIpFetcher>(_fetcher);
        services.AddSingleton<IDnsRecordOperator>(_operator);
        services.AddSingleton<IPlatformRegistry>(new PlatformRegistry(new IProviderComponent[] { _operator }));
        services.AddSingleton<ISecretCipher>(TestCredentialKey.Cipher);
        // Singleton with the simulated clock: mirrors production (the rule-34 cache is shared
        // across scopes) and lets the cache expire together with the simulated time.
        services.AddSingleton<IpSourceService>(_ => new IpSourceService(_fetcher, new DdnsServiceTests.FakeIpSourceSnapshotStore(), () => _now));
        services.AddScoped<DdnsService>();
        services.AddRecordingWebhookNotifier();
        _provider = services.BuildServiceProvider();
        using var scope = _provider.CreateScope();
        scope.ServiceProvider.GetRequiredService<AppDbContext>().Database.EnsureCreated();
    }

    public void Dispose()
    {
        _provider.Dispose();
        _sqlite.Dispose();
    }

    private DdnsHostedService Hosted() =>
        new(_provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<DdnsHostedService>.Instance,
            () => _now, (ts, ct) => { _now += ts; return Task.CompletedTask; });

    private async Task<int> SeedRecordAsync(int intervalSeconds, bool enabled = true, string domain = "ddns.example.com")
    {
        using var scope = _provider.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var credential = new DnsAuthConfig
        {
            Name = "cred",
            ProviderType = "aliyun",
            AccessKeyId = "ak-test",
            AccessKeySecret = TestCredentialKey.Cipher.Encrypt("sk-test"),
        };
        var source = new PublicIpSource
        {
            Name = "src",
            Provider = "url",
            ParseRule = "plain_ip",
            Url = "https://ip.example/x",
            AddressFamily = "ipv4",
        };
        db.DnsAuthConfigs.Add(credential);
        db.PublicIpSources.Add(source);
        await db.SaveChangesAsync();
        var record = new DdnsRecord
        {
            Domain = domain,
            DnsAuthConfigId = credential.Id,
            IpSourceId = source.Id,
            UpdateIntervalSeconds = intervalSeconds,
            Enabled = enabled,
        };
        db.DdnsRecords.Add(record);
        await db.SaveChangesAsync();
        return record.Id;
    }

    // H1: only enabled records run; a disabled record never reaches the cloud (rule 31)
    [Fact]
    public async Task RunPass_OnlyRunsEnabledRecords()
    {
        await SeedRecordAsync(intervalSeconds: 60, enabled: true, domain: "a.example.com");
        await SeedRecordAsync(intervalSeconds: 60, enabled: false, domain: "b.example.com");
        await Hosted().RunPassAsync(CancellationToken.None);
        Assert.Equal(1, _fetcher.Fetches);
    }

    // H2: each record runs at its own interval; passes in between leave it alone (rule 23)
    [Fact]
    public async Task RunPass_RunsEachRecordAtItsOwnInterval()
    {
        await SeedRecordAsync(intervalSeconds: 60);
        var svc = Hosted();
        await svc.RunPassAsync(CancellationToken.None); // t0: due (never ran)
        Assert.Equal(1, _fetcher.Fetches);
        _now = _start.AddSeconds(30);
        await svc.RunPassAsync(CancellationToken.None); // t0+30: not due
        Assert.Equal(1, _fetcher.Fetches);
        _now = _start.AddSeconds(60);
        await svc.RunPassAsync(CancellationToken.None); // t0+60: due again
        Assert.Equal(2, _fetcher.Fetches);
    }

    // H3: the loop runs one pass, then stops when the delay is cancelled
    [Fact]
    public async Task RunLoop_StopsWhenCancelled()
    {
        await SeedRecordAsync(intervalSeconds: 60);
        using var cts = new CancellationTokenSource();
        var svc = new DdnsHostedService(
            _provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<DdnsHostedService>.Instance,
            () => _now, (ts, ct) => { _now += ts; cts.Cancel(); return Task.CompletedTask; });
        await svc.RunLoopAsync(cts.Token);
        Assert.Equal(1, _fetcher.Fetches); // exactly one pass ran before the cancellation
    }
}
