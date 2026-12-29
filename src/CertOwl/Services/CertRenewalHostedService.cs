using CertOwl.Core.Models;
using CertOwl.Data;
using Microsoft.EntityFrameworkCore;

namespace CertOwl.Services;

/// <summary>Per-certificate daily retry budget (rule 7): at most limit retries per certificate per day, auto-reset when the (UTC) day rolls over.</summary>
internal sealed class DailyRetryBudget
{
    private readonly int _limit;
    private readonly Func<DateTime> _utcNow;
    private readonly Dictionary<int, int> _used = new();
    private DateOnly _day;

    public DailyRetryBudget(int limit, Func<DateTime> utcNow)
    {
        _limit = limit;
        _utcNow = utcNow;
        _day = DateOnly.FromDateTime(utcNow());
    }

    /// <summary>Claims one retry slot, returning which attempt of the day this is (1-based); returns null once the daily limit is reached.</summary>
    public int? TryClaim(int certId)
    {
        ResetIfNewDay();
        _used.TryGetValue(certId, out var n);
        if (n >= _limit)
            return null;
        _used[certId] = n + 1;
        return n + 1;
    }

    /// <summary>Clears the counters once the current (UTC) date changes.</summary>
    public void ResetIfNewDay()
    {
        var today = DateOnly.FromDateTime(_utcNow());
        if (today > _day)
        {
            _used.Clear();
            _day = today;
        }
    }
}

/// <summary>Scheduled certificate renewal background service (rules 5-7).
/// <list type="bullet">
/// <item>Rule 5: every day at <c>Renewal:CheckHourUtc</c>:<c>...CheckMinuteUtc</c> (default 00:30 UTC), check the validity of all certificates.</item>
/// <item>Rule 6: trigger renewal when fewer than <c>Renewal:DaysBeforeExpire</c> days remain before expiry (default 10).</item>
/// <item>Rule 7: failed items retry one round every <c>Renewal:RetryIntervalMinutes</c> minutes (default 120),
///       at most 5 retries per certificate per day; counters reset and a fresh scan runs at the next day's check point.</item>
/// </list>
/// </summary>
public class CertRenewalHostedService : BackgroundService
{
    private const int MaxDailyRetries = 5;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IConfiguration _config;
    private readonly ILogger<CertRenewalHostedService> _logger;

    /// <summary>Current UTC time. Defaults to the real clock; tests inject a fake clock to avoid really waiting 2 hours.</summary>
    private readonly Func<DateTime> _utcNow;

    /// <summary>Delay function. Defaults to the real Task.Delay; tests inject a fake delay to advance the virtual clock instantly.</summary>
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <summary>The day's retry budget (rule 7).</summary>
    private readonly DailyRetryBudget _budget;

    /// <summary>Constructor for production use.</summary>
    public CertRenewalHostedService(
        IServiceScopeFactory scopeFactory,
        IConfiguration config,
        ILogger<CertRenewalHostedService> logger)
        : this(scopeFactory, config, logger, () => DateTime.UtcNow, Task.Delay)
    {
    }

    /// <summary>Constructor with injectable clock and delay, letting tests drive multi-day scheduling without real waiting.</summary>
    internal CertRenewalHostedService(
        IServiceScopeFactory scopeFactory,
        IConfiguration config,
        ILogger<CertRenewalHostedService> logger,
        Func<DateTime> utcNow,
        Func<TimeSpan, CancellationToken, Task> delay)
    {
        _scopeFactory = scopeFactory;
        _config = config;
        _logger = logger;
        _utcNow = utcNow;
        _delay = delay;
        _budget = new DailyRetryBudget(MaxDailyRetries, utcNow);
    }

    /// <summary>Time of day of the daily check (UTC), default 00:30 (rule 5).</summary>
    internal TimeSpan DailyCheckAt => TimeSpan.FromMinutes(
        _config.GetValue("Renewal:CheckHourUtc", 0) * 60
        + _config.GetValue("Renewal:CheckMinuteUtc", 30));

    /// <summary>Retry interval, default 2 hours (rule 7).</summary>
    internal TimeSpan RetryInterval => TimeSpan.FromMinutes(_config.GetValue("Renewal:RetryIntervalMinutes", 120));

    protected override Task ExecuteAsync(CancellationToken stoppingToken) => RunLoopAsync(stoppingToken);

    /// <summary>
    /// Main loop: align to the next daily check point → daily scan (rules 5, 6) → retry failed items at the retry interval during the day (rule 7) →
    /// return to the next check point and rescan. Guarantees the daily scan runs every day; never gets trapped in retries.
    /// </summary>
    internal async Task RunLoopAsync(CancellationToken ct)
    {
        _logger.LogInformation("CertRenewalHostedService started.");

        var nextCheck = NextDailyCheckUtc(_utcNow(), DailyCheckAt);
        while (!ct.IsCancellationRequested)
        {
            await DelayUntilAsync(nextCheck, ct);
            if (ct.IsCancellationRequested) break;

            _budget.ResetIfNewDay();
            var daysBeforeExpire = _config.GetValue("Renewal:DaysBeforeExpire", 10);
            await RunDailyCheckAsync(daysBeforeExpire, ct);

            // Retry failed items once per interval for the rest of the day, up to the next daily check point; if less than one round of time remains, leave it to tomorrow's scan.
            var deadline = nextCheck.AddDays(1);
            while (!ct.IsCancellationRequested && _utcNow().Add(RetryInterval) < deadline)
            {
                await DelayUntilAsync(_utcNow().Add(RetryInterval), ct);
                _budget.ResetIfNewDay();
                await RunRetryPassAsync(ct);
            }

            nextCheck = deadline;
        }
    }

    /// <summary>Computes the next daily check point (UTC) strictly later than nowUtc.</summary>
    internal static DateTime NextDailyCheckUtc(DateTime nowUtc, TimeSpan timeOfDay)
    {
        var next = nowUtc.Date + timeOfDay;
        if (next <= nowUtc)
            next = next.AddDays(1);
        return next;
    }

    private async Task DelayUntilAsync(DateTime targetUtc, CancellationToken ct)
    {
        var span = targetUtc - _utcNow();
        if (span > TimeSpan.Zero)
            await _delay(span, ct);
    }

    /// <summary>Daily scan (rules 5, 6): check validity and trigger renewals.</summary>
    protected internal virtual async Task RunDailyCheckAsync(int daysBeforeExpire, CancellationToken ct)
    {
        _logger.LogInformation("Starting daily certificate expiry check, days in advance = {Days}", daysBeforeExpire);
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var certService = scope.ServiceProvider.GetRequiredService<CertificateService>();
            var renewedIds = await certService.CheckAndRenewExpiringAsync(daysBeforeExpire, ct);
            _logger.LogInformation("Daily check complete, renewed {Count} certificate(s): [{Ids}]",
                renewedIds.Count, string.Join(", ", renewedIds));

            // Rule 43 / CI15-004: after the renewal pass, evaluate the expiring-soon tiers —
            // renewed certificates already carry their new expiry, so the scan sees fresh dates.
            // GetService keeps test hosts that register no notifier working; the scan never
            // throws (its own contract), so the certificate check is never put at risk.
            var notifier = scope.ServiceProvider.GetService<IWebhookNotifier>();
            if (notifier != null)
            {
                await notifier.ScanCertExpiringAsync(ct);
            }
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Unhandled exception during the daily certificate check.");
        }
    }

    /// <summary>One retry pass (rule 7): tries each certificate currently in RenewFailed once, bounded by the daily limit.</summary>
    protected internal virtual async Task RunRetryPassAsync(CancellationToken ct)
    {
        List<(int CertId, string DomainName)> failedCerts;
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var rows = await db.Certificates
                .Where(c => c.Status == "RenewFailed")
                .Select(c => new { c.Id, c.DomainName })
                .ToListAsync(ct);
            failedCerts = rows.Select(x => (x.Id, x.DomainName)).ToList();
        }
        catch (Exception ex) when (!ct.IsCancellationRequested)
        {
            _logger.LogError(ex, "Exception while querying certificates whose renewal failed.");
            return;
        }

        foreach (var (certId, domainName) in failedCerts)
        {
            var attempt = _budget.TryClaim(certId);
            if (attempt is null)
            {
                _logger.LogDebug("Certificate id={Id} ({Domain}) already retried {Max} times today, skipping.", certId, domainName, MaxDailyRetries);
                continue;
            }

            _logger.LogInformation("Retrying renewal for certificate id={Id} ({Domain}), attempt {Attempt} today.", certId, domainName, attempt);
            try
            {
                using var scope = _scopeFactory.CreateScope();
                var certService = scope.ServiceProvider.GetRequiredService<CertificateService>();
                var result = await certService.RenewCertificateAsync(certId, ct);
                if (result.Success)
                    _logger.LogInformation("Retry renewal succeeded: id={Id} ({Domain}).", certId, domainName);
                else
                    _logger.LogWarning("Retry renewal failed: id={Id} ({Domain}): {Msg}", certId, domainName, result.Message);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogError(ex, "Unhandled exception while retrying renewal for certificate id={Id}.", certId);
            }
        }
    }

    /// <summary>Daily retry limit, exposed for test assertions.</summary>
    internal const int DailyRetryLimit = MaxDailyRetries;
}
