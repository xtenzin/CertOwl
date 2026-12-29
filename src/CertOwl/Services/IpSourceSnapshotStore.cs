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

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<DbIpSourceSnapshotStore> _logger;

    public DbIpSourceSnapshotStore(IServiceScopeFactory scopeFactory, ILogger<DbIpSourceSnapshotStore> logger)
    {
        _scopeFactory = scopeFactory;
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
            if (source == null)
                return; // the source was deleted meanwhile; nothing to refresh
            source.LastFetchedAt = DateTime.UtcNow;
            if (outcome.ErrorMessage == null)
            {
                source.LastIp = outcome.Ip;
                source.LastErrorMessage = null;
            }
            else
            {
                // Rule 38: a failure keeps the last successful IP and only refreshes the reason.
                source.LastErrorMessage = Clip(outcome.ErrorMessage);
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
