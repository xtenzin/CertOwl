using CertOwl.Core.Models;
using CertOwl.Data;
using Microsoft.EntityFrameworkCore;

namespace CertOwl.Services;

/// <summary>Records the last-fetch snapshot (time, latest IP, last error) of a saved IP source (rule 38).</summary>
public interface IIpSourceSnapshotStore
{
    /// <summary>
    /// Records the outcome of one real fetch of a saved source. Best effort by contract: the
    /// implementation never throws; a write failure is logged and swallowed so the fetch run
    /// itself is never broken by bookkeeping.
    /// </summary>
    Task RecordAsync(int sourceId, IpSourceTestOutcome outcome, CancellationToken ct = default);
}

/// <summary>Database-backed snapshot store; each record opens its own short-lived context.</summary>
public class DbIpSourceSnapshotStore : IIpSourceSnapshotStore
{
    // Same clip convention as DdnsService error messages (rule 38: error is clipped to 300 chars).
    private const int MaxErrorChars = 300;

    // CI15-006: three consecutive real failures trigger one notice per failure round.
    private const int ConsecutiveFailureNoticeThreshold = 3;

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly IWebhookNotifier _webhook;
    private readonly ILogger<DbIpSourceSnapshotStore> _logger;

    public DbIpSourceSnapshotStore(IServiceScopeFactory scopeFactory, IWebhookNotifier webhook, ILogger<DbIpSourceSnapshotStore> logger)
    {
        _scopeFactory = scopeFactory;
        _webhook = webhook;
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task RecordAsync(int sourceId, IpSourceTestOutcome outcome, CancellationToken ct = default)
    {
        try
        {
            // The store is a singleton (it serves the singleton IpSourceService), so each record
            // runs inside its own scope to resolve the scoped AppDbContext.
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var source = await db.PublicIpSources.FindAsync(new object?[] { sourceId }, ct);
            var streakKey = SettingKeys.IpSourceFailStreakPrefix + sourceId;
            var notifiedKey = SettingKeys.IpSourceFailNotifiedPrefix + sourceId;
            if (source == null)
            {
                // The source was deleted meanwhile; drop its streak bookkeeping and refresh nothing.
                await db.AppSettings.Where(s => s.Key == streakKey || s.Key == notifiedKey).ExecuteDeleteAsync(ct);
                return;
            }
            source.LastFetchedAt = DateTime.UtcNow;
            if (outcome.ErrorMessage == null)
            {
                source.LastIp = outcome.Ip;
                source.LastErrorMessage = null;

                // CI15-006: a success clears the failure round.
                await db.AppSettings.Where(s => s.Key == streakKey || s.Key == notifiedKey).ExecuteDeleteAsync(ct);
            }
            else
            {
                // Rule 38: a failure keeps the last successful IP and only refreshes the reason.
                source.LastErrorMessage = Clip(outcome.ErrorMessage);

                // CI15-006: count the consecutive real failures; the third one notifies once and
                // the round stays quiet until a success clears it.
                var streakRow = await db.AppSettings.FindAsync(new object?[] { streakKey }, ct);
                var streak = (streakRow != null && int.TryParse(streakRow.Value, out var n) ? n : 0) + 1;
                if (streakRow == null)
                    db.AppSettings.Add(new AppSetting { Key = streakKey, Value = streak.ToString(), UpdatedAt = DateTime.UtcNow });
                else
                {
                    streakRow.Value = streak.ToString();
                    streakRow.UpdatedAt = DateTime.UtcNow;
                }
                var notified = await db.AppSettings.FindAsync(new object?[] { notifiedKey }, ct);
                if (streak >= ConsecutiveFailureNoticeThreshold && notified == null)
                {
                    db.AppSettings.Add(new AppSetting { Key = notifiedKey, Value = "1", UpdatedAt = DateTime.UtcNow });
                    _webhook.NotifyIpSourceFetchFailed(sourceId, source.Name, streak, outcome.ErrorMessage);
                }
            }
            await db.SaveChangesAsync(ct);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Failed to record the fetch snapshot of ip source {SourceId}.", sourceId);
        }
    }

    private static string Clip(string text) => text.Length <= MaxErrorChars ? text : text[..MaxErrorChars] + "...";
}
