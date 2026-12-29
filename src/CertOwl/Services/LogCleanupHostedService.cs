namespace CertOwl.Services;

/// <summary>
/// Scheduled activity log cleanup (rules 40-41): one pass every day at 03:00 UTC. The hour is
/// hard-coded (CI15-002) and deliberately offset from the 00:30 certificate check; the retention
/// itself is read from the app_settings store on every pass, so page edits apply at once.
/// </summary>
public class LogCleanupHostedService : BackgroundService
{
    /// <summary>Time of day of the daily cleanup (UTC), hard-coded to 03:00 (rule 41).</summary>
    internal static readonly TimeSpan CleanupAt = new(3, 0, 0);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<LogCleanupHostedService> _logger;

    /// <summary>Current UTC time. Defaults to the real clock; tests inject a fake clock.</summary>
    private readonly Func<DateTime> _utcNow;

    /// <summary>Delay function. Defaults to the real Task.Delay; tests inject a fake delay.</summary>
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <summary>Constructor for production use.</summary>
    /// <param name="scopeFactory">Scope factory for the per-pass service resolution.</param>
    /// <param name="logger">Logger.</param>
    public LogCleanupHostedService(IServiceScopeFactory scopeFactory, ILogger<LogCleanupHostedService> logger)
        : this(scopeFactory, logger, () => DateTime.UtcNow, Task.Delay)
    {
    }

    /// <summary>Constructor with injectable clock and delay, letting tests drive multi-day scheduling without real waiting.</summary>
    /// <param name="scopeFactory">Scope factory for the per-pass service resolution.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="utcNow">Clock source.</param>
    /// <param name="delay">Delay function.</param>
    internal LogCleanupHostedService(
        IServiceScopeFactory scopeFactory,
        ILogger<LogCleanupHostedService> logger,
        Func<DateTime> utcNow,
        Func<TimeSpan, CancellationToken, Task> delay)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _utcNow = utcNow;
        _delay = delay;
    }

    /// <summary>Starts the scheduling loop.</summary>
    /// <param name="stoppingToken">Shutdown token.</param>
    /// <returns>The loop task.</returns>
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => RunLoopAsync(stoppingToken);

    /// <summary>Main loop: align to the next 03:00 UTC, run one cleanup pass, repeat daily.</summary>
    /// <param name="ct">Shutdown token.</param>
    /// <returns>The loop task.</returns>
    internal async Task RunLoopAsync(CancellationToken ct)
    {
        _logger.LogInformation("LogCleanupHostedService started.");
        var next = CertRenewalHostedService.NextDailyCheckUtc(_utcNow(), CleanupAt);
        while (!ct.IsCancellationRequested)
        {
            var span = next - _utcNow();
            if (span > TimeSpan.Zero) await _delay(span, ct);
            if (ct.IsCancellationRequested) break;

            try
            {
                using var scope = _scopeFactory.CreateScope();
                var cleanup = scope.ServiceProvider.GetRequiredService<ActivityLogCleanupService>();
                var deleted = await cleanup.CleanupAsync(ct);
                _logger.LogInformation("Daily activity log cleanup deleted {Count} log item(s) beyond the retention.", deleted);
            }
            catch (Exception ex) when (!ct.IsCancellationRequested)
            {
                _logger.LogError(ex, "Unhandled exception during the daily activity log cleanup.");
            }

            next = next.AddDays(1);
        }
    }
}
