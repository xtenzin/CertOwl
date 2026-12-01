using System;
using System.Collections.Generic;
using System.Threading;
using System.Threading.Tasks;
using CertOwl.Services;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CertOwl.Tests;

/// <summary>Scheduled certificate renewal tests (rules 5-7). Clock and delay are both injected, so multi-day scheduling can be simulated instantly.</summary>
public class CertRenewalSchedulerTests
{
    private static IConfiguration EmptyConfig() =>
        new ConfigurationBuilder().AddInMemoryCollection(new Dictionary<string, string>()).Build();

    private static IServiceScopeFactory TrivialScopeFactory() =>
        new ServiceCollection().BuildServiceProvider().GetRequiredService<IServiceScopeFactory>();

    /// <summary>Test subclass that records when daily checks and retry rounds happen; does not call real database logic.</summary>
    private sealed class RecordingService : CertRenewalHostedService
    {
        private readonly Func<DateTime> _clock;
        public List<(string Kind, DateTime AtUtc)> Events { get; } = new();
        public CancellationTokenSource Cts { get; } = new();

        public RecordingService(Func<DateTime> clock, Func<TimeSpan, CancellationToken, Task> delay)
            : base(TrivialScopeFactory(), EmptyConfig(), NullLogger<CertRenewalHostedService>.Instance, clock, delay)
        {
            _clock = clock;
        }

        protected internal override Task RunDailyCheckAsync(int daysBeforeExpire, CancellationToken ct)
        {
            Events.Add(("check", _clock()));
            // End the simulation once the second daily check is observed (regression target: the daily scan must come back every day)
            if (Events.FindAll(e => e.Kind == "check").Count >= 2)
                Cts.Cancel();
            return Task.CompletedTask;
        }

        protected internal override Task RunRetryPassAsync(CancellationToken ct)
        {
            Events.Add(("retry", _clock()));
            return Task.CompletedTask;
        }
    }

    // Rule 5: the next checkpoint is the 00:30 UTC strictly later than the current time
    [Theory]
    [InlineData(2026, 1, 1, 0, 0, 2026, 1, 1, 0, 30)]  // before 00:30 → same day 00:30
    [InlineData(2026, 1, 1, 0, 30, 2026, 1, 2, 0, 30)]  // exactly at 00:30 → next day (strictly later)
    [InlineData(2026, 1, 1, 10, 0, 2026, 1, 2, 0, 30)]  // after 00:30 → next day
    [InlineData(2026, 12, 31, 23, 0, 2027, 1, 1, 0, 30)] // year rollover
    public void NextDailyCheckUtc_AlwaysNextFutureSlot(
        int y, int mo, int d, int h, int mi, int ey, int emo, int ed, int eh, int emi)
    {
        var now = new DateTime(y, mo, d, h, mi, 0, DateTimeKind.Utc);
        var next = CertRenewalHostedService.NextDailyCheckUtc(now, TimeSpan.FromMinutes(30));
        Assert.Equal(new DateTime(ey, emo, ed, eh, emi, 0, DateTimeKind.Utc), next);
    }

    // Default config: daily check at 00:30 UTC (rule 5), retry every 2 hours (rule 7)
    [Fact]
    public void ConfigDefaults_MatchRules()
    {
        var svc = new CertRenewalHostedService(
            TrivialScopeFactory(), EmptyConfig(), NullLogger<CertRenewalHostedService>.Instance);
        Assert.Equal(TimeSpan.FromMinutes(30), svc.DailyCheckAt);
        Assert.Equal(TimeSpan.FromHours(2), svc.RetryInterval);
    }

    // Regression: the main loop must return to the daily scan every day. The old
    // implementation's exit condition never became true, so the service stayed stuck in
    // the retry loop forever and never ran the daily check again after the first one.
    [Fact]
    public async Task RunLoop_ReturnsToDailyCheck_EveryDay()
    {
        var now = new DateTime(2026, 1, 1, 0, 0, 0, DateTimeKind.Utc);
        Func<DateTime> clock = () => now;
        Func<TimeSpan, CancellationToken, Task> fakeDelay = (ts, ct) => { now += ts; return Task.CompletedTask; };

        var svc = new RecordingService(clock, fakeDelay);
        var loop = svc.RunLoopAsync(svc.Cts.Token);
        var finished = await Task.WhenAny(loop, Task.Delay(TimeSpan.FromSeconds(10)));
        Assert.Same(loop, finished); // timing out means the loop never gets back to the daily check (regression)
        await loop;

        var checks = svc.Events.FindAll(e => e.Kind == "check");
        Assert.Equal(2, checks.Count);
        Assert.Equal(new DateTime(2026, 1, 1, 0, 30, 0, DateTimeKind.Utc), checks[0].AtUtc);
        Assert.Equal(new DateTime(2026, 1, 2, 0, 30, 0, DateTimeKind.Utc), checks[1].AtUtc);

        // Between the two checks: retry rounds every 2 hours starting at 02:30, 11 rounds that day (after 22:30 it is left to the next day)
        var retries = svc.Events.FindAll(e => e.Kind == "retry");
        Assert.Equal(11, retries.Count);
        Assert.Equal(new DateTime(2026, 1, 1, 2, 30, 0, DateTimeKind.Utc), retries[0].AtUtc);
        Assert.Equal(new DateTime(2026, 1, 1, 22, 30, 0, DateTimeKind.Utc), retries[^1].AtUtc);
    }

    // Rule 7: the same certificate retries at most 5 times per day, resets across days (UTC), and different certificates do not affect each other
    [Fact]
    public void DailyRetryBudget_LimitsPerDayAndResetsNextDay()
    {
        var now = new DateTime(2026, 1, 1, 0, 30, 0, DateTimeKind.Utc);
        Func<DateTime> clock = () => now;
        var budget = new DailyRetryBudget(5, clock);

        for (int i = 1; i <= 5; i++)
            Assert.Equal(i, budget.TryClaim(42));
        Assert.Null(budget.TryClaim(42)); // the 6th claim is rejected

        Assert.Equal(1, budget.TryClaim(43)); // other certificates count independently

        now = now.AddDays(1); // past UTC midnight
        Assert.Equal(1, budget.TryClaim(42)); // new day, counting restarts
    }
}
