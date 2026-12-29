using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CertOwl.Tests;

public class DdnsServiceTests : IDisposable
{
    private readonly TestSqliteDatabase _sqlite = new();
    private readonly DbContextOptions<AppDbContext> _options;

    // Fetch fake: replays a canned body (or failure) for every fetch. Shared with the hosted
    // service tests in this assembly.
    internal sealed class FakeIpFetcher : IIpFetcher
    {
        public string Body { get; set; } = "1.2.3.4";
        public bool FetchOk { get; set; } = true;
        public string? FetchError { get; set; }
        public TimeSpan Delay { get; set; }
        public int Fetches { get; private set; }

        public async Task<IpFetchResult> FetchAsync(string provider, string url, CancellationToken ct = default)
        {
            Fetches++;
            if (Delay > TimeSpan.Zero)
                await Task.Delay(Delay, ct);
            return FetchOk ? IpFetchResult.Success(Body) : IpFetchResult.Failure(null, FetchError ?? "fetch failed");
        }
    }

    // In-memory record operator: keeps rows, records every call as a short phrase.
    internal sealed class FakeRecordOperator : IDnsRecordOperator
    {
        public string ProviderType { get; set; } = "aliyun";
        public List<DnsRecordRow> Rows { get; } = new();
        public List<string> Calls { get; } = new();
        public List<string?> CreatedDescriptions { get; } = new();
        public List<string?> UpdatedDescriptions { get; } = new();
        public Exception? ThrowOnList { get; set; }

        public Task<List<DnsRecordRow>> ListRecordsAsync(string domain, string recordName, DnsAuthConfig credential, CancellationToken ct = default)
        {
            Calls.Add("list");
            if (ThrowOnList != null)
                throw ThrowOnList;
            return Task.FromResult(Rows.ToList());
        }

        public Task CreateRecordAsync(string domain, string recordName, string type, IReadOnlyList<string> values, DnsAuthConfig credential, string? description = null, CancellationToken ct = default)
        {
            Calls.Add($"create {type} [{string.Join(",", values)}]");
            CreatedDescriptions.Add(description);
            Rows.Add(new DnsRecordRow(recordName, type, values.ToList(), "row-" + (Rows.Count + 1)));
            return Task.CompletedTask;
        }

        public Task UpdateRecordAsync(string domain, string recordName, string type, string recordId, IReadOnlyList<string> values, DnsAuthConfig credential, string? description = null, CancellationToken ct = default)
        {
            Calls.Add($"update {recordId} [{string.Join(",", values)}]");
            UpdatedDescriptions.Add(description);
            var index = Rows.FindIndex(r => r.Id == recordId);
            if (index >= 0)
                Rows[index] = Rows[index] with { Values = values.ToList() };
            return Task.CompletedTask;
        }

        public Task DeleteRecordAsync(string domain, string recordName, string recordId, DnsAuthConfig credential, CancellationToken ct = default)
        {
            Calls.Add($"delete {recordId}");
            Rows.RemoveAll(r => r.Id == recordId);
            return Task.CompletedTask;
        }
    }

    // In-memory snapshot recorder: counts and lists the snapshots the store received (rule 38).
    // Shared with the IP source tests in this assembly.
    internal sealed class FakeIpSourceSnapshotStore : IIpSourceSnapshotStore
    {
        public int Records { get; private set; }
        public List<(int SourceId, IpSourceTestOutcome Outcome)> Recorded { get; } = new();

        public Task RecordAsync(int sourceId, IpSourceTestOutcome outcome, CancellationToken ct = default)
        {
            Records++;
            Recorded.Add((sourceId, outcome));
            return Task.CompletedTask;
        }
    }

    public DdnsServiceTests()
    {
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_sqlite.ConnString).Options;
        using var db = new AppDbContext(_options);
        db.Database.EnsureCreated();
    }

    public void Dispose() => _sqlite.Dispose();

    private DdnsService Service(FakeIpFetcher fetcher, FakeRecordOperator op) =>
        Service(new IpSourceService(fetcher, new FakeIpSourceSnapshotStore()), op);

    // Overload for the cache tests: several runs must share one IpSourceService instance.
    private DdnsService Service(IpSourceService ipSource, FakeRecordOperator op, RecordingWebhookNotifier? notifier = null) =>
        new(new AppDbContext(_options), ipSource, new PlatformRegistry(new[] { op }), TestCredentialKey.Cipher, notifier ?? new RecordingWebhookNotifier(), NullLogger<DdnsService>.Instance);

    // Seeds a credential (encrypted secret), an ipv4/ipv6 source and one DDNS record; returns the record id.
    private async Task<int> SeedRecordAsync(string domain = "ddns.example.com", string family = "ipv4",
        string currentIp = "", string lastResult = "", bool enabled = true, string? description = null)
    {
        using var db = new AppDbContext(_options);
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
            AddressFamily = family,
        };
        db.DnsAuthConfigs.Add(credential);
        db.PublicIpSources.Add(source);
        await db.SaveChangesAsync();
        var record = new DdnsRecord
        {
            Domain = domain,
            DnsAuthConfigId = credential.Id,
            IpSourceId = source.Id,
            UpdateIntervalSeconds = 600,
            Enabled = enabled,
            Description = description,
            CurrentIp = currentIp,
            LastResult = lastResult,
        };
        db.DdnsRecords.Add(record);
        await db.SaveChangesAsync();
        return record.Id;
    }

    // S1: first run creates the A record, snapshots the IP and logs the run
    [Fact]
    public async Task Execute_NoCloudRecord_CreatesSnapshotsAndLogs()
    {
        var id = await SeedRecordAsync();
        var fetcher = new FakeIpFetcher { Body = "1.2.3.4" };
        var op = new FakeRecordOperator();
        var result = await Service(fetcher, op).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Auto);
        Assert.True(result.Success);
        Assert.Equal("auto", result.ActionType);
        Assert.Equal("ddns.example.com", result.Domain);
        Assert.Equal(new[] { "list", "create A [1.2.3.4]" }, op.Calls);
        using var db = new AppDbContext(_options);
        var record = await db.DdnsRecords.SingleAsync(r => r.Id == id);
        Assert.Equal("1.2.3.4", record.CurrentIp);
        Assert.NotNull(record.LastUpdatedAt);
        Assert.NotNull(record.LastRunAt); // rule 36: the heartbeat moves on every scheduled run
        Assert.Equal("SUCCESS", record.LastResult);
        Assert.Equal(string.Empty, record.LastErrorMessage);
        var log = await db.ActivityLogs.SingleAsync();
        Assert.Equal("ddns_record", log.TargetType);
        Assert.Equal(id, log.TargetId);
        Assert.Equal("DdnsUpdate", log.ActionType);
        Assert.Equal("Success", log.Result);
        Assert.Contains("\"outcome\":\"created\"", log.Detail);
        Assert.Contains("\"action_type\":\"auto\"", log.Detail);
    }

    // S2: a scheduled run whose IP did not change and whose last run succeeded skips the cloud
    // entirely (rule 23), writes no activity log (rule 35) and only moves the heartbeat (rule 36)
    [Fact]
    public async Task Execute_AutoUnchangedAfterSuccess_SkipsCloud_Quietly()
    {
        var id = await SeedRecordAsync(currentIp: "1.2.3.4", lastResult: "SUCCESS");
        var fetcher = new FakeIpFetcher { Body = "1.2.3.4" };
        var op = new FakeRecordOperator();
        var result = await Service(fetcher, op).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Auto);
        Assert.True(result.Success);
        Assert.Empty(op.Calls); // not even a list call
        using var db = new AppDbContext(_options);
        var record = await db.DdnsRecords.SingleAsync(r => r.Id == id);
        Assert.Null(record.LastUpdatedAt); // untouched: the record was never actually updated
        Assert.NotNull(record.LastRunAt); // rule 36: the heartbeat moves even on a skip
        Assert.Empty(await db.ActivityLogs.ToListAsync()); // rule 35: a skipped run logs nothing
    }

    // S3: a failed last run is always retried, even when the IP did not change (rule 26)
    [Fact]
    public async Task Execute_AutoAfterFailure_RetriesDespiteSameIp()
    {
        var id = await SeedRecordAsync(currentIp: "1.2.3.4", lastResult: "FAILED");
        var fetcher = new FakeIpFetcher { Body = "1.2.3.4" };
        var op = new FakeRecordOperator();
        op.Rows.Add(new DnsRecordRow("ddns.example.com", "A", new[] { "1.2.3.4" }, "row-1"));
        var result = await Service(fetcher, op).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Auto);
        Assert.True(result.Success);
        Assert.Equal(new[] { "list" }, op.Calls); // reconciled; the cloud already matched
        using var db = new AppDbContext(_options);
        var record = await db.DdnsRecords.SingleAsync(r => r.Id == id);
        Assert.Equal("SUCCESS", record.LastResult); // the stale failure is cleared
        Assert.Null(record.LastUpdatedAt); // unchanged: no cloud write happened
    }

    // S4: a changed IP updates the first target row in place and deletes the extra rows
    [Fact]
    public async Task Execute_Ipv4Changed_UpdatesFirstRowAndDeletesExtras()
    {
        var id = await SeedRecordAsync(currentIp: "1.2.3.4", lastResult: "SUCCESS");
        var fetcher = new FakeIpFetcher { Body = "9.9.9.9" };
        var op = new FakeRecordOperator();
        op.Rows.Add(new DnsRecordRow("ddns.example.com", "A", new[] { "1.2.3.4" }, "row-1"));
        op.Rows.Add(new DnsRecordRow("ddns.example.com", "A", new[] { "8.8.8.8" }, "row-2"));
        var result = await Service(fetcher, op).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Auto);
        Assert.True(result.Success);
        Assert.Equal(new[] { "list", "update row-1 [9.9.9.9]", "delete row-2" }, op.Calls);
        using var db = new AppDbContext(_options);
        var record = await db.DdnsRecords.SingleAsync(r => r.Id == id);
        Assert.Equal("9.9.9.9", record.CurrentIp);
        Assert.NotNull(record.LastUpdatedAt);
    }

    // S5: a conflicting record type fails the automatic run and leaves the cloud untouched (rule 32)
    [Fact]
    public async Task Execute_ConflictWithoutOverwrite_FailsAndKeepsCloud()
    {
        var id = await SeedRecordAsync();
        var fetcher = new FakeIpFetcher { Body = "1.2.3.4" };
        var op = new FakeRecordOperator();
        op.Rows.Add(new DnsRecordRow("ddns.example.com", "CNAME", new[] { "cdn.example.net" }, "row-1"));
        var result = await Service(fetcher, op).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Auto);
        Assert.False(result.Success);
        Assert.Contains("other type(s) [CNAME]", result.ErrorMessage);
        Assert.Equal(new[] { "list" }, op.Calls); // nothing was sent to the cloud
        using var db = new AppDbContext(_options);
        var record = await db.DdnsRecords.SingleAsync(r => r.Id == id);
        Assert.Equal("FAILED", record.LastResult);
        Assert.Equal(string.Empty, record.CurrentIp); // the last known good IP survives
        var log = await db.ActivityLogs.SingleAsync();
        Assert.Equal("Failure", log.Result);
        Assert.NotNull(log.ErrorMessage);
    }

    // S6: a manual overwrite run deletes every row and recreates the target record (rule 32)
    [Fact]
    public async Task Execute_Overwrite_DeletesAllAndRecreates()
    {
        var id = await SeedRecordAsync();
        var fetcher = new FakeIpFetcher { Body = "1.2.3.4" };
        var op = new FakeRecordOperator();
        op.Rows.Add(new DnsRecordRow("ddns.example.com", "CNAME", new[] { "cdn.example.net" }, "row-1"));
        var result = await Service(fetcher, op).ExecuteAsync(id, overwrite: true, DdnsActionTypes.Manual);
        Assert.True(result.Success);
        Assert.Equal(new[] { "list", "delete row-1", "create A [1.2.3.4]" }, op.Calls);
        using var db = new AppDbContext(_options);
        var record = await db.DdnsRecords.SingleAsync(r => r.Id == id);
        Assert.Equal("SUCCESS", record.LastResult);
        Assert.Equal("1.2.3.4", record.CurrentIp);
    }

    // S7: a parsed IP whose family disagrees with the source declaration fails the run
    [Fact]
    public async Task Execute_FamilyMismatch_Fails()
    {
        var id = await SeedRecordAsync(family: "ipv4");
        var fetcher = new FakeIpFetcher { Body = "2001:db8::1" };
        var op = new FakeRecordOperator();
        var result = await Service(fetcher, op).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Auto);
        Assert.False(result.Success);
        Assert.Contains("is IPV6 but the source declares IPV4", result.ErrorMessage);
        Assert.Empty(op.Calls);
    }

    // S8: a fetch failure fails the run with the fetcher's error and never touches the cloud
    [Fact]
    public async Task Execute_FetchFails_FailsWithFetcherError()
    {
        var id = await SeedRecordAsync();
        var fetcher = new FakeIpFetcher { FetchOk = false, FetchError = "HTTP 503" };
        var op = new FakeRecordOperator();
        var result = await Service(fetcher, op).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Auto);
        Assert.False(result.Success);
        Assert.Equal("HTTP 503", result.ErrorMessage);
        Assert.Empty(op.Calls);
        using var db = new AppDbContext(_options);
        var record = await db.DdnsRecords.SingleAsync(r => r.Id == id);
        Assert.Equal("FAILED", record.LastResult);
        Assert.Equal("HTTP 503", record.LastErrorMessage);
    }

    // S9: a manual run always reconciles, so the execution dialog can correct a drifted cloud state
    [Fact]
    public async Task Execute_Manual_BypassesLocalCacheSkip()
    {
        var id = await SeedRecordAsync(currentIp: "1.2.3.4", lastResult: "SUCCESS");
        var fetcher = new FakeIpFetcher { Body = "1.2.3.4" };
        var op = new FakeRecordOperator();
        op.Rows.Add(new DnsRecordRow("ddns.example.com", "A", new[] { "1.2.3.4" }, "row-1"));
        var result = await Service(fetcher, op).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Manual);
        Assert.True(result.Success);
        Assert.Equal(new[] { "list" }, op.Calls); // reached the cloud, found it matching
        using var db = new AppDbContext(_options);
        var log = await db.ActivityLogs.SingleAsync();
        Assert.Contains("\"outcome\":\"unchanged\"", log.Detail);
        Assert.Contains("\"action_type\":\"manual\"", log.Detail);
    }

    // S10: an ipv6 source drives AAAA records
    [Fact]
    public async Task Execute_Ipv6Source_CreatesAaaaRecord()
    {
        var id = await SeedRecordAsync(family: "ipv6");
        var fetcher = new FakeIpFetcher { Body = "2001:db8::1" };
        var op = new FakeRecordOperator();
        var result = await Service(fetcher, op).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Auto);
        Assert.True(result.Success);
        Assert.Equal(new[] { "list", "create AAAA [2001:db8::1]" }, op.Calls);
        using var db = new AppDbContext(_options);
        var record = await db.DdnsRecords.SingleAsync(r => r.Id == id);
        Assert.Equal("2001:db8::1", record.CurrentIp);
    }

    // S11: a provider exception fails the run with the provider's message, bounded
    [Fact]
    public async Task Execute_ProviderThrows_FailsWithMessage()
    {
        var id = await SeedRecordAsync();
        var fetcher = new FakeIpFetcher { Body = "1.2.3.4" };
        var op = new FakeRecordOperator { ThrowOnList = new InvalidOperationException("boom") };
        var result = await Service(fetcher, op).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Auto);
        Assert.False(result.Success);
        Assert.Equal("boom", result.ErrorMessage);
        using var db = new AppDbContext(_options);
        var record = await db.DdnsRecords.SingleAsync(r => r.Id == id);
        Assert.Equal("FAILED", record.LastResult);
        Assert.Equal("boom", record.LastErrorMessage);
    }

    // S13: the record description rides along to the create call (rule 33)
    [Fact]
    public async Task Execute_Creates_PassesDescription()
    {
        var id = await SeedRecordAsync(description: "edge box in Chengdu");
        var fetcher = new FakeIpFetcher { Body = "1.2.3.4" };
        var op = new FakeRecordOperator();
        var result = await Service(fetcher, op).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Auto);
        Assert.True(result.Success);
        Assert.Equal(new[] { "edge box in Chengdu" }, op.CreatedDescriptions);
    }

    // S14: the record description rides along to the update call (rule 33)
    [Fact]
    public async Task Execute_Updates_PassesDescription()
    {
        var id = await SeedRecordAsync(description: "edge box in Chengdu");
        var fetcher = new FakeIpFetcher { Body = "1.2.3.4" };
        var op = new FakeRecordOperator();
        op.Rows.Add(new DnsRecordRow("ddns.example.com", "A", new[] { "5.6.7.8" }, "row-1"));
        var result = await Service(fetcher, op).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Auto);
        Assert.True(result.Success);
        Assert.Equal(new[] { "edge box in Chengdu" }, op.UpdatedDescriptions);
    }

    // S12: a missing record returns a failed result without touching anything
    [Fact]
    public async Task Execute_MissingRecord_Fails()
    {
        var fetcher = new FakeIpFetcher();
        var op = new FakeRecordOperator();
        var result = await Service(fetcher, op).ExecuteAsync(9999, overwrite: false, DdnsActionTypes.Auto);
        Assert.False(result.Success);
        Assert.Equal(string.Empty, result.Domain);
        Assert.Empty(op.Calls);
        Assert.Equal(0, fetcher.Fetches);
    }

    // ── IP source result cache (rule 34) and last-run heartbeat (rule 36) ──

    // C1: within the buffer window a second automatic run reuses the cached result — no real
    // request, no second cloud round, and the skipped run stays out of the activity log.
    [Fact]
    public async Task Execute_AutoWithinCacheWindow_ReusesCachedResult()
    {
        var id = await SeedRecordAsync();
        var fetcher = new FakeIpFetcher { Body = "1.2.3.4" };
        var op = new FakeRecordOperator();
        var snapshot = new FakeIpSourceSnapshotStore();
        var ipSource = new IpSourceService(fetcher, snapshot);
        var first = await Service(ipSource, op).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Auto);
        Assert.True(first.Success);
        Assert.Equal(1, fetcher.Fetches);
        var second = await Service(ipSource, op).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Auto);
        Assert.True(second.Success);
        Assert.Equal(1, fetcher.Fetches); // the cache answered the second run
        Assert.Equal(1, snapshot.Records); // rule 38: only the real fetch refreshed the snapshot
        Assert.Equal(new[] { "list", "create A [1.2.3.4]" }, op.Calls); // no second cloud round
        using var db = new AppDbContext(_options);
        var log = await db.ActivityLogs.SingleAsync(); // only the first (created) run logged
        Assert.Contains("\"outcome\":\"created\"", log.Detail);
    }

    // C2: after the buffer window expires, the next run fetches for real again.
    [Fact]
    public async Task Execute_AutoAfterCacheExpiry_FetchesAgain()
    {
        var id = await SeedRecordAsync();
        var fetcher = new FakeIpFetcher { Body = "1.2.3.4" };
        var op = new FakeRecordOperator();
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        var ipSource = new IpSourceService(fetcher, new FakeIpSourceSnapshotStore(), () => now);
        await Service(ipSource, op).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Auto);
        Assert.Equal(1, fetcher.Fetches);
        now = now.AddSeconds(6); // past the 5-second window
        await Service(ipSource, op).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Auto);
        Assert.Equal(2, fetcher.Fetches);
    }

    // C3: a failed fetch is never cached; the next run retries immediately.
    [Fact]
    public async Task Execute_FailedFetch_NotCached()
    {
        var id = await SeedRecordAsync();
        var fetcher = new FakeIpFetcher { FetchOk = false, FetchError = "boom" };
        var op = new FakeRecordOperator();
        var ipSource = new IpSourceService(fetcher, new FakeIpSourceSnapshotStore());
        var first = await Service(ipSource, op).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Auto);
        Assert.False(first.Success);
        var second = await Service(ipSource, op).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Auto);
        Assert.False(second.Success);
        Assert.Equal(2, fetcher.Fetches); // both runs hit the real fetcher
    }

    // C4: a manual run bypasses the cache and forces a real request even right after an
    // automatic run has filled it.
    [Fact]
    public async Task Execute_Manual_BypassesCache()
    {
        var id = await SeedRecordAsync(currentIp: "1.2.3.4", lastResult: "SUCCESS");
        var fetcher = new FakeIpFetcher { Body = "1.2.3.4" };
        var op = new FakeRecordOperator();
        op.Rows.Add(new DnsRecordRow("ddns.example.com", "A", new[] { "1.2.3.4" }, "row-1"));
        var ipSource = new IpSourceService(fetcher, new FakeIpSourceSnapshotStore());
        await Service(ipSource, op).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Auto); // fills the cache, skips
        Assert.Equal(1, fetcher.Fetches);
        await Service(ipSource, op).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Manual); // bypasses the cache
        Assert.Equal(2, fetcher.Fetches);
    }

    // C5: concurrent calls that arrive while the window is empty merge into one real request
    // (single flight); every caller still receives the parsed result.
    [Fact]
    public async Task FetchCurrent_ConcurrentCalls_MergeIntoOneRequest()
    {
        using var db = new AppDbContext(_options);
        var source = new PublicIpSource
        {
            Name = "src",
            Provider = "url",
            ParseRule = "plain_ip",
            Url = "https://ip.example/x",
            AddressFamily = "ipv4",
        };
        db.PublicIpSources.Add(source);
        await db.SaveChangesAsync();
        var fetcher = new FakeIpFetcher { Body = "1.2.3.4", Delay = TimeSpan.FromMilliseconds(150) };
        var ipSource = new IpSourceService(fetcher, new FakeIpSourceSnapshotStore());
        var results = await Task.WhenAll(
            ipSource.FetchCurrentAsync(source, false, CancellationToken.None),
            ipSource.FetchCurrentAsync(source, false, CancellationToken.None),
            ipSource.FetchCurrentAsync(source, false, CancellationToken.None));
        Assert.Equal(1, fetcher.Fetches); // one real request, three callers
        Assert.All(results, r => Assert.Equal("1.2.3.4", r.Ip));
    }


    // R3 (rule 43): a run that wrote the cloud emits DDNS_UPDATED carrying the new IP.
    [Fact]
    public async Task Execute_CreatesRecord_EmitsDdnsUpdated()
    {
        var id = await SeedRecordAsync();
        var fetcher = new FakeIpFetcher { Body = "1.2.3.4" };
        var op = new FakeRecordOperator();
        var notifier = new RecordingWebhookNotifier();
        var result = await Service(new IpSourceService(fetcher, new FakeIpSourceSnapshotStore()), op, notifier).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Auto);
        Assert.True(result.Success);
        var job = Assert.Single(notifier.Jobs);
        Assert.Equal(WebhookEventType.DdnsUpdated, job.Event);
        Assert.Equal("ddns_record", job.TargetType);
        Assert.Equal(id, job.TargetId);
        Assert.Equal("1.2.3.4", (string?)job.Data["ip"]);
    }

    // R3 (rule 43): a quiet skip is not an event; a failed run emits DDNS_UPDATE_FAILED.
    [Fact]
    public async Task Execute_QuietSkip_EmitsNothing_FailedRunEmitsFailed()
    {
        var id = await SeedRecordAsync(currentIp: "1.2.3.4", lastResult: "SUCCESS");
        var fetcher = new FakeIpFetcher { Body = "1.2.3.4" };
        var skipNotifier = new RecordingWebhookNotifier();
        await Service(new IpSourceService(fetcher, new FakeIpSourceSnapshotStore()), new FakeRecordOperator(), skipNotifier).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Auto);
        Assert.Empty(skipNotifier.Jobs); // the rule-35 boundary: a skipped run is not pushed

        var failOp = new FakeRecordOperator { ThrowOnList = new HttpRequestException("cloud unreachable") };
        var failNotifier = new RecordingWebhookNotifier();
        var result = await Service(new IpSourceService(fetcher, new FakeIpSourceSnapshotStore()), failOp, failNotifier).ExecuteAsync(id, overwrite: false, DdnsActionTypes.Manual);
        Assert.False(result.Success);
        var job = Assert.Single(failNotifier.Jobs);
        Assert.Equal(WebhookEventType.DdnsUpdateFailed, job.Event);
        Assert.Equal(id, job.TargetId);
    }
}
