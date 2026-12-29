using CertOwl.Core.Models;
using CertOwl.Data;
using Microsoft.EntityFrameworkCore;

namespace CertOwl.Services;

/// <summary>
/// Scheduled DDNS background service (rules 23, 31): every tick, every enabled record that is
/// due runs once, each at its own interval, always in the non-overwriting automatic mode. The
/// due times live in memory — the update frequency is a local behavior (rule 23), and a restart
/// simply re-runs every record once, which the local IP cache then short-circuits.
/// </summary>
public class DdnsHostedService : BackgroundService
{
    // The loop wakes every 10 seconds so the shortest allowed record interval (rule 23) is honored.
    private static readonly TimeSpan Tick = TimeSpan.FromSeconds(10);

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<DdnsHostedService> _logger;
    private readonly Func<DateTime> _utcNow;
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    // Next due time per record id; entries of deleted or disabled records are dropped per pass.
    private readonly Dictionary<int, DateTime> _nextDue = new();

    /// <summary>Constructor for production use.</summary>
    /// <param name="scopeFactory">Creates the per-pass scope.</param>
    /// <param name="logger">Logger.</param>
    public DdnsHostedService(IServiceScopeFactory scopeFactory, ILogger<DdnsHostedService> logger)
        : this(scopeFactory, logger, () => DateTime.UtcNow, Task.Delay)
    {
    }

    /// <summary>Constructor with injectable clock and delay, letting tests drive the schedule instantly.</summary>
    /// <param name="scopeFactory">Creates the per-pass scope.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="utcNow">Current UTC time.</param>
    /// <param name="delay">Delay function.</param>
    internal DdnsHostedService(
        IServiceScopeFactory scopeFactory,
        ILogger<DdnsHostedService> logger,
        Func<DateTime> utcNow,
        Func<TimeSpan, CancellationToken, Task> delay)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _utcNow = utcNow;
        _delay = delay;
    }

    /// <inheritdoc />
    protected override Task ExecuteAsync(CancellationToken stoppingToken) => RunLoopAsync(stoppingToken);

    /// <summary>Main loop: one pass now, then a pass every tick until cancellation.</summary>
    /// <param name="ct">Cancellation token.</param>
    internal async Task RunLoopAsync(CancellationToken ct)
    {
        _logger.LogInformation("DdnsHostedService started.");
        while (!ct.IsCancellationRequested)
        {
            try
            {
                await RunPassAsync(ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                _logger.LogError(e, "DDNS pass failed.");
            }
            try
            {
                await _delay(Tick, ct);
            }
            catch (OperationCanceledException)
            {
                break;
            }
        }
        _logger.LogInformation("DdnsHostedService stopped.");
    }

    /// <summary>One scheduling pass: every enabled record that is due runs once, automatically and non-overwriting.</summary>
    /// <param name="ct">Cancellation token.</param>
    protected internal virtual async Task RunPassAsync(CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var ddns = scope.ServiceProvider.GetRequiredService<DdnsService>();
        var now = _utcNow();
        var records = await db.DdnsRecords.Where(r => r.Enabled).ToListAsync(ct);

        // Drop the schedule of records that were deleted or disabled since the last pass.
        var alive = records.Select(r => r.Id).ToHashSet();
        foreach (var id in _nextDue.Keys.Where(id => !alive.Contains(id)).ToList())
            _nextDue.Remove(id);

        foreach (var record in records)
        {
            if (ct.IsCancellationRequested)
                break;
            if (_nextDue.TryGetValue(record.Id, out var next) && now < next)
                continue;
            _nextDue[record.Id] = now.AddSeconds(record.UpdateIntervalSeconds);
            try
            {
                await ddns.ExecuteAsync(record.Id, overwrite: false, DdnsActionTypes.Auto, ct);
            }
            catch (OperationCanceledException) when (ct.IsCancellationRequested)
            {
                break;
            }
            catch (Exception e)
            {
                // A single bad record must not stop the pass; the record's own result already
                // carries the failure for the UI and the activity log.
                _logger.LogError(e, "DDNS auto run failed for record {Id} ({Domain}).", record.Id, record.Domain);
            }
        }
    }
}
