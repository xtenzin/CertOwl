using CertOwl.Data;
using Microsoft.EntityFrameworkCore;

namespace CertOwl.Services;

/// <summary>
/// Deletes activity logs older than the configured retention (rules 40-42). The retention lives
/// in the app_settings store and is read on every pass, so a page edit takes effect immediately
/// without a restart. A retention of 0 means "keep everything": nothing is deleted, and the
/// manual button follows the same policy (CI15-003).
/// </summary>
public class ActivityLogCleanupService
{
    private readonly AppDbContext _db;
    private readonly AppSettingService _settings;

    /// <summary>Constructor.</summary>
    /// <param name="db">Database context.</param>
    /// <param name="settings">Settings store carrying the retention.</param>
    public ActivityLogCleanupService(AppDbContext db, AppSettingService settings)
    {
        _db = db;
        _settings = settings;
    }

    /// <summary>Runs one cleanup pass and returns how many rows were deleted.</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The number of deleted log rows; 0 when the retention is unlimited.</returns>
    public async Task<int> CleanupAsync(CancellationToken ct = default)
    {
        var days = await _settings.GetRetentionDaysAsync(ct);
        if (days <= 0) return 0; // rule 42: 0 means unlimited; the manual button obeys the same policy
        var cutoff = DateTime.UtcNow.AddDays(-days);
        return await _db.ActivityLogs.Where(l => l.CreatedAt < cutoff).ExecuteDeleteAsync(ct);
    }
}
