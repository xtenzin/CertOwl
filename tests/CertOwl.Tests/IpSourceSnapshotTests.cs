using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CertOwl.Tests;

/// <summary>
/// Rule 38: the last-fetch snapshot of a saved IP source. The store is exercised against a real
/// SQLite database; the fetcher is the shared fake, so no network access happens here.
/// </summary>
public class IpSourceSnapshotTests : IDisposable
{
    private readonly TestSqliteDatabase _sqlite = new();
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly ServiceProvider _provider;

    public IpSourceSnapshotTests()
    {
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_sqlite.ConnString).Options;
        using (var db = new AppDbContext(_options))
        {
            db.Database.EnsureCreated();
        }
        // The store is a singleton in production and resolves the scoped context through a scope;
        // a minimal provider mirrors that wiring without hosting a web app.
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_sqlite.ConnString));
        _provider = services.BuildServiceProvider();
    }

    public void Dispose()
    {
        _provider.Dispose();
        _sqlite.Dispose();
    }

    private DbIpSourceSnapshotStore Store(RecordingWebhookNotifier? notifier = null) =>
        new(_provider.GetRequiredService<IServiceScopeFactory>(), notifier ?? new RecordingWebhookNotifier(), NullLogger<DbIpSourceSnapshotStore>.Instance);

    private async Task<int> SeedSourceAsync()
    {
        using var db = new AppDbContext(_options);
        var source = new PublicIpSource
        {
            Name = "src",
            Provider = "url",
            ParseRule = "plain_ip",
            Url = "https://example.invalid/ip",
            AddressFamily = "ipv4",
        };
        db.PublicIpSources.Add(source);
        await db.SaveChangesAsync();
        return source.Id;
    }

    private async Task<PublicIpSource> LoadSourceAsync(int id)
    {
        using var db = new AppDbContext(_options);
        return await db.PublicIpSources.AsNoTracking().SingleAsync(s => s.Id == id);
    }

    // A successful fetch records the time and IP and clears any previous failure reason.
    [Fact]
    public async Task RecordAsync_Success_SetsSnapshotAndClearsError()
    {
        var id = await SeedSourceAsync();
        using (var db = new AppDbContext(_options))
        {
            var source = await db.PublicIpSources.SingleAsync(s => s.Id == id);
            source.LastIp = "9.9.9.9";
            source.LastErrorMessage = "old failure";
            await db.SaveChangesAsync();
        }
        await Store().RecordAsync(id, IpSourceTestOutcome.Ok("1.2.3.4", "1.2.3.4", AddressFamily.Ipv4));
        var after = await LoadSourceAsync(id);
        Assert.NotNull(after.LastFetchedAt);
        Assert.Equal("1.2.3.4", after.LastIp);
        Assert.Null(after.LastErrorMessage);
    }

    // A failed fetch records the reason and keeps the last successful IP (rule 38).
    [Fact]
    public async Task RecordAsync_Failure_KeepsLastIp()
    {
        var id = await SeedSourceAsync();
        using (var db = new AppDbContext(_options))
        {
            var source = await db.PublicIpSources.SingleAsync(s => s.Id == id);
            source.LastIp = "9.9.9.9";
            await db.SaveChangesAsync();
        }
        await Store().RecordAsync(id, IpSourceTestOutcome.Fail(null, "HTTP 500"));
        var after = await LoadSourceAsync(id);
        Assert.NotNull(after.LastFetchedAt);
        Assert.Equal("9.9.9.9", after.LastIp);
        Assert.Equal("HTTP 500", after.LastErrorMessage);
    }

    // Recording against a source that no longer exists is a silent no-op.
    [Fact]
    public async Task RecordAsync_UnknownSource_DoesNothing()
    {
        await Store().RecordAsync(999999, IpSourceTestOutcome.Ok("1.2.3.4", "1.2.3.4", AddressFamily.Ipv4));
        using var db = new AppDbContext(_options);
        Assert.Empty(await db.PublicIpSources.ToListAsync());
    }

    // Failure reasons are clipped to 300 characters with a "..." suffix (same convention as DdnsService).
    [Fact]
    public async Task RecordAsync_LongError_IsClipped()
    {
        var id = await SeedSourceAsync();
        await Store().RecordAsync(id, IpSourceTestOutcome.Fail(null, new string('x', 400)));
        var after = await LoadSourceAsync(id);
        Assert.NotNull(after.LastErrorMessage);
        Assert.Equal(303, after.LastErrorMessage!.Length); // 300 chars + "..."
        Assert.EndsWith("...", after.LastErrorMessage);
    }

    // FetchCurrentAsync integration: the first call fetches for real and refreshes the snapshot;
    // the second call is answered from the cache and records nothing more.
    [Fact]
    public async Task FetchCurrent_RefreshesSnapshotOnlyOnRealFetch()
    {
        var id = await SeedSourceAsync();
        Assert.Null((await LoadSourceAsync(id)).LastFetchedAt);
        var fetcher = new DdnsServiceTests.FakeIpFetcher { Body = "1.2.3.4" };
        var service = new IpSourceService(fetcher, Store());
        var first = await service.FetchCurrentAsync(await LoadSourceAsync(id), bypassCache: false);
        Assert.Equal("1.2.3.4", first.Ip);
        Assert.Equal(1, fetcher.Fetches);
        var second = await service.FetchCurrentAsync(await LoadSourceAsync(id), bypassCache: false);
        Assert.Equal("1.2.3.4", second.Ip);
        Assert.Equal(1, fetcher.Fetches); // the cache answered the second call
        var after = await LoadSourceAsync(id);
        Assert.NotNull(after.LastFetchedAt); // the real fetch refreshed the snapshot
        Assert.Equal("1.2.3.4", after.LastIp);
        Assert.Null(after.LastErrorMessage);
    }


    // R3 (CI15-006): the third consecutive real failure emits one aggregated notice; the notice
    // is not repeated while the streak grows, and a success silently re-arms the count.
    [Fact]
    public async Task Record_ConsecutiveFailures_EmitsSingleStreakNotice()
    {
        var sourceId = await SeedSourceAsync();
        var notifier = new RecordingWebhookNotifier();
        var store = Store(notifier);
        var fail = new IpSourceTestOutcome("", null, null, "timeout");
        await store.RecordAsync(sourceId, fail);
        await store.RecordAsync(sourceId, fail);
        Assert.Empty(notifier.Jobs); // the threshold is three
        await store.RecordAsync(sourceId, fail);
        var job = Assert.Single(notifier.Jobs);
        Assert.Equal(WebhookEventType.IpSourceFetchFailed, job.Event);
        Assert.Equal("ip_source", job.TargetType);
        Assert.Equal(sourceId, job.TargetId);
        Assert.Equal(3, job.Data["consecutive_failures"]);
        await store.RecordAsync(sourceId, fail); // the streak grows; the notice stays single
        Assert.Single(notifier.Jobs);
        var ok = new IpSourceTestOutcome("1.2.3.4", "1.2.3.4", AddressFamily.Ipv4, null);
        await store.RecordAsync(sourceId, ok);
        Assert.Single(notifier.Jobs); // a success re-arms silently
        await store.RecordAsync(sourceId, fail);
        await store.RecordAsync(sourceId, fail);
        Assert.Single(notifier.Jobs); // two strikes, still below the threshold
        await store.RecordAsync(sourceId, fail);
        Assert.Equal(2, notifier.Jobs.Count); // re-armed after the success, so a second notice goes out
    }
}
