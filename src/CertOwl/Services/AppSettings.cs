using CertOwl.Data;
using Microsoft.EntityFrameworkCore;

namespace CertOwl.Services;

/// <summary>
/// Program-managed keys and defaults of the app_settings store (P2-03 TB01-008). Two keys are
/// user-facing settings edited through the API; the remaining prefixes carry small runtime state
/// that must survive a restart but belongs to no single entity row: the expiring-soon tier a
/// certificate has already been notified at (rule 43, CI15-004) and the consecutive-failure
/// streak of an IP source (rule 43, CI15-006).
/// </summary>
public static class SettingKeys
{
    /// <summary>Activity log retention days; 0 means keep everything (rule 40).</summary>
    public const string LogRetentionDays = "log_retention_days";

    /// <summary>Comma-separated cert-expiring notification thresholds in days, descending (rule 43).</summary>
    public const string CertExpiringThresholds = "cert_expiring_thresholds";

    /// <summary>Prefix + certificate id → tightest expiring tier already notified (CI15-004).</summary>
    public const string CertExpiringNotifiedPrefix = "cert_expiring_notified:";

    /// <summary>Prefix + IP source id → consecutive real-fetch failures so far (CI15-006).</summary>
    public const string IpSourceFailStreakPrefix = "ip_source_fail_streak:";

    /// <summary>Prefix + IP source id → set once the current failure round has been notified (CI15-006).</summary>
    public const string IpSourceFailNotifiedPrefix = "ip_source_fail_notified:";

    /// <summary>Retention used when the setting was never written: 90 days (rule 40).</summary>
    public const int DefaultRetentionDays = 90;

    /// <summary>Expiring tiers used when the setting was never written: 30/14/7 days (rule 43).</summary>
    public static readonly int[] DefaultThresholds = [30, 14, 7];
}

/// <summary>Typed access to the app_settings store; scoped with the database context.</summary>
public class AppSettingService
{
    private readonly AppDbContext _db;

    /// <summary>Constructor.</summary>
    /// <param name="db">Database context.</param>
    public AppSettingService(AppDbContext db)
    {
        _db = db;
    }

    /// <summary>Reads one raw value; null when the key was never written.</summary>
    /// <param name="key">Setting key.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The stored value or null.</returns>
    public async Task<string?> GetAsync(string key, CancellationToken ct = default) =>
        (await _db.AppSettings.FindAsync(new object?[] { key }, ct))?.Value;

    /// <summary>Writes one value, inserting or updating; the timestamp moves on every write.</summary>
    /// <param name="key">Setting key.</param>
    /// <param name="value">Setting value.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The save task.</returns>
    public async Task SetAsync(string key, string value, CancellationToken ct = default)
    {
        var row = await _db.AppSettings.FindAsync(new object?[] { key }, ct);
        if (row == null)
        {
            _db.AppSettings.Add(new Core.Models.AppSetting { Key = key, Value = value, UpdatedAt = DateTime.UtcNow });
        }
        else
        {
            row.Value = value;
            row.UpdatedAt = DateTime.UtcNow;
        }
        await _db.SaveChangesAsync(ct);
    }

    /// <summary>Deletes one key; a missing key is ignored.</summary>
    /// <param name="key">Setting key.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The save task.</returns>
    public async Task RemoveAsync(string key, CancellationToken ct = default) =>
        await _db.AppSettings.Where(s => s.Key == key).ExecuteDeleteAsync(ct);

    /// <summary>Retention days; a missing or unreadable value falls back to the default (rule 40).</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The retention in days; 0 means unlimited.</returns>
    public async Task<int> GetRetentionDaysAsync(CancellationToken ct = default)
    {
        var raw = await GetAsync(SettingKeys.LogRetentionDays, ct);
        return int.TryParse(raw, out var days) && days >= 0 ? days : SettingKeys.DefaultRetentionDays;
    }

    /// <summary>Expiring thresholds; a missing or malformed value falls back to the default trio (rule 43).</summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The thresholds in days, in the stored order.</returns>
    public async Task<int[]> GetThresholdsAsync(CancellationToken ct = default)
    {
        var raw = await GetAsync(SettingKeys.CertExpiringThresholds, ct);
        if (string.IsNullOrWhiteSpace(raw)) return (int[])SettingKeys.DefaultThresholds.Clone();
        var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var values = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out values[i])) return (int[])SettingKeys.DefaultThresholds.Clone();
        }
        return values;
    }

    /// <summary>Writes the retention days.</summary>
    /// <param name="days">Retention in days; 0 means unlimited.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The save task.</returns>
    public Task SetRetentionDaysAsync(int days, CancellationToken ct = default) =>
        SetAsync(SettingKeys.LogRetentionDays, days.ToString(), ct);

    /// <summary>Writes the thresholds in the given (descending) order.</summary>
    /// <param name="thresholds">Thresholds in days.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The save task.</returns>
    public Task SetThresholdsAsync(int[] thresholds, CancellationToken ct = default) =>
        SetAsync(SettingKeys.CertExpiringThresholds, string.Join(",", thresholds), ct);
}
