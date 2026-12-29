using System.Threading.Channels;
using CertOwl.Core.Models;
using CertOwl.Data;
using Microsoft.EntityFrameworkCore;

namespace CertOwl.Services;

/// <summary>
/// One queued webhook delivery: the event, its target entity and the business payload
/// (rule 46). The dispatcher merges the target fields into <c>data</c> at send time.
/// </summary>
/// <param name="Event">The event type to push.</param>
/// <param name="TargetType">domain, ddns_record or ip_source (CI15-010).</param>
/// <param name="TargetId">The target entity id.</param>
/// <param name="Data">The event-specific payload fields with snake_case keys.</param>
/// <param name="OccurredAt">When the event happened (UTC).</param>
public record WebhookJob(WebhookEventType Event, string TargetType, int TargetId, IReadOnlyDictionary<string, object?> Data, DateTime OccurredAt);

/// <summary>
/// Emits webhook events into the delivery queue (rule 43). Emission never blocks the caller and
/// never throws — delivery, the 1/5/15-minute retries and the final-failure activity log are the
/// dispatcher's job (rule 45, CI14-002). The expiring-soon tier scan (CI15-004) lives here too
/// because its per-certificate dedup state is webhook bookkeeping.
/// </summary>
public interface IWebhookNotifier
{
    /// <summary>Announces a certificate entering an expiring-soon tier (rule 43).</summary>
    /// <param name="domainId">The domain the certificate belongs to.</param>
    /// <param name="domain">The domain name.</param>
    /// <param name="expiresAt">The certificate expiry (UTC).</param>
    /// <param name="daysLeft">Whole days until expiry.</param>
    void NotifyCertExpiring(int domainId, string domain, DateTime expiresAt, int daysLeft);

    /// <summary>Announces a successful certificate issuance.</summary>
    /// <param name="domainId">The domain the certificate was issued for.</param>
    /// <param name="domain">The domain name.</param>
    void NotifyCertIssued(int domainId, string domain);

    /// <summary>Announces a failed certificate issuance.</summary>
    /// <param name="domainId">The domain the certificate was to be issued for.</param>
    /// <param name="domain">The domain name.</param>
    /// <param name="errorMessage">The failure reason.</param>
    void NotifyCertIssueFailed(int domainId, string domain, string? errorMessage);

    /// <summary>Announces a successful certificate renewal.</summary>
    /// <param name="domainId">The domain the certificate belongs to.</param>
    /// <param name="domain">The domain name.</param>
    void NotifyCertRenewed(int domainId, string domain);

    /// <summary>Announces a failed certificate renewal.</summary>
    /// <param name="domainId">The domain the certificate belongs to.</param>
    /// <param name="domain">The domain name.</param>
    /// <param name="errorMessage">The failure reason.</param>
    void NotifyCertRenewFailed(int domainId, string domain, string? errorMessage);

    /// <summary>Announces a DDNS record whose cloud entry was written successfully.</summary>
    /// <param name="recordId">The DDNS record id.</param>
    /// <param name="domain">The DDNS domain.</param>
    /// <param name="ip">The IP now carried by the cloud record.</param>
    void NotifyDdnsUpdated(int recordId, string domain, string? ip);

    /// <summary>Announces a failed DDNS update run.</summary>
    /// <param name="recordId">The DDNS record id.</param>
    /// <param name="domain">The DDNS domain.</param>
    /// <param name="ip">The IP the run had resolved, when it had one.</param>
    void NotifyDdnsUpdateFailed(int recordId, string domain, string? ip);

    /// <summary>Announces an IP source that failed its real fetches consecutively (CI15-006).</summary>
    /// <param name="sourceId">The IP source id.</param>
    /// <param name="sourceName">The IP source name.</param>
    /// <param name="consecutiveFailures">The streak that triggered the notice.</param>
    /// <param name="lastError">The latest failure reason.</param>
    void NotifyIpSourceFetchFailed(int sourceId, string sourceName, int consecutiveFailures, string? lastError);

    /// <summary>
    /// Evaluates the expiring-soon tiers for every live certificate and pushes CERT_EXPIRING for
    /// the tiers not announced yet (CI15-004: once per certificate per tier, re-armed by a
    /// successful renewal). Never throws.
    /// </summary>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The scan task.</returns>
    Task ScanCertExpiringAsync(CancellationToken ct = default);
}

/// <summary>
/// Singleton notifier: typed emit methods plus the daily tier scan. The queue is unbounded and
/// in-memory — a restart drops undelivered events, which matches the best-effort contract of
/// rule 45 (only the final delivery failure is durable, as an activity log entry).
/// </summary>
public class WebhookNotifier : IWebhookNotifier
{
    private readonly IServiceScopeFactory _scopeFactory;
    private readonly ILogger<WebhookNotifier> _logger;

    /// <summary>Current UTC time. Defaults to the real clock; tests inject a fake clock to drive the tier scan.</summary>
    private readonly Func<DateTime> _utcNow;

    /// <summary>The delivery queue read by <see cref="WebhookDispatcher"/>.</summary>
    internal Channel<WebhookJob> Queue { get; } = Channel.CreateUnbounded<WebhookJob>();

    /// <summary>Constructor for production use.</summary>
    /// <param name="scopeFactory">Scope factory for the tier scan.</param>
    /// <param name="logger">Logger.</param>
    public WebhookNotifier(IServiceScopeFactory scopeFactory, ILogger<WebhookNotifier> logger)
        : this(scopeFactory, logger, () => DateTime.UtcNow)
    {
    }

    /// <summary>Constructor with an injectable clock.</summary>
    /// <param name="scopeFactory">Scope factory for the tier scan.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="utcNow">Clock source.</param>
    internal WebhookNotifier(IServiceScopeFactory scopeFactory, ILogger<WebhookNotifier> logger, Func<DateTime> utcNow)
    {
        _scopeFactory = scopeFactory;
        _logger = logger;
        _utcNow = utcNow;
    }

    /// <inheritdoc />
    public void NotifyCertExpiring(int domainId, string domain, DateTime expiresAt, int daysLeft) =>
        Enqueue(new(WebhookEventType.CertExpiring, "domain", domainId,
            new Dictionary<string, object?> { ["domain"] = domain, ["expires_at"] = expiresAt, ["days_left"] = daysLeft },
            _utcNow()));

    /// <inheritdoc />
    public void NotifyCertIssued(int domainId, string domain) =>
        Enqueue(new(WebhookEventType.CertIssued, "domain", domainId,
            ResultData(domain, true, null), _utcNow()));

    /// <inheritdoc />
    public void NotifyCertIssueFailed(int domainId, string domain, string? errorMessage) =>
        Enqueue(new(WebhookEventType.CertIssueFailed, "domain", domainId,
            ResultData(domain, false, errorMessage), _utcNow()));

    /// <inheritdoc />
    public void NotifyCertRenewed(int domainId, string domain) =>
        Enqueue(new(WebhookEventType.CertRenewed, "domain", domainId,
            ResultData(domain, true, null), _utcNow()));

    /// <inheritdoc />
    public void NotifyCertRenewFailed(int domainId, string domain, string? errorMessage) =>
        Enqueue(new(WebhookEventType.CertRenewFailed, "domain", domainId,
            ResultData(domain, false, errorMessage), _utcNow()));

    /// <inheritdoc />
    public void NotifyDdnsUpdated(int recordId, string domain, string? ip) =>
        Enqueue(new(WebhookEventType.DdnsUpdated, "ddns_record", recordId,
            new Dictionary<string, object?> { ["domain"] = domain, ["ip"] = ip, ["result"] = "success" },
            _utcNow()));

    /// <inheritdoc />
    public void NotifyDdnsUpdateFailed(int recordId, string domain, string? ip) =>
        Enqueue(new(WebhookEventType.DdnsUpdateFailed, "ddns_record", recordId,
            new Dictionary<string, object?> { ["domain"] = domain, ["ip"] = ip, ["result"] = "failed" },
            _utcNow()));

    /// <inheritdoc />
    public void NotifyIpSourceFetchFailed(int sourceId, string sourceName, int consecutiveFailures, string? lastError) =>
        Enqueue(new(WebhookEventType.IpSourceFetchFailed, "ip_source", sourceId,
            new Dictionary<string, object?>
            {
                ["ip_source_name"] = sourceName,
                ["consecutive_failures"] = consecutiveFailures,
                ["last_error"] = lastError,
            },
            _utcNow()));

    /// <inheritdoc />
    public async Task ScanCertExpiringAsync(CancellationToken ct = default)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var thresholds = await ReadThresholdsAsync(db, ct);
            if (thresholds.Length == 0) return;

            var now = _utcNow();
            var certs = await db.Certificates
                .Where(c => c.Status == "Issued" || c.Status == "RenewFailed")
                .ToListAsync(ct);

            // Per-certificate dedup state (CI15-004): the tightest tier already announced, kept in
            // the app_settings store so a restart does not re-announce a tier.
            var prefix = SettingKeys.CertExpiringNotifiedPrefix;
            var stateRows = await db.AppSettings.Where(s => s.Key.StartsWith(prefix)).ToListAsync(ct);
            var announced = new Dictionary<int, int>();
            foreach (var row in stateRows)
            {
                var idText = row.Key[prefix.Length..];
                if (int.TryParse(idText, out var certId) && int.TryParse(row.Value, out var tier) && tier > 0)
                    announced[certId] = tier;
            }

            var liveIds = certs.Select(c => c.Id).ToHashSet();
            foreach (var cert in certs)
            {
                var daysLeft = (int)Math.Floor((cert.ExpiresAt - now).TotalDays);
                if (daysLeft < 0) continue; // already expired — no longer "expiring soon"
                var tightest = thresholds.Where(t => daysLeft <= t).DefaultIfEmpty(0).Min();
                if (tightest <= 0) continue; // beyond the loosest tier
                if (announced.TryGetValue(cert.Id, out var done) && done <= tightest) continue; // this tier or tighter already went out

                NotifyCertExpiring(cert.DomainId, cert.DomainName, cert.ExpiresAt, daysLeft);

                var key = prefix + cert.Id;
                if (announced.ContainsKey(cert.Id))
                {
                    var row = stateRows.First(s => s.Key == key);
                    row.Value = tightest.ToString();
                    row.UpdatedAt = now;
                }
                else
                {
                    db.AppSettings.Add(new AppSetting { Key = key, Value = tightest.ToString(), UpdatedAt = now });
                }
            }

            // State of certificates that no longer exist is dropped so the store stays tidy.
            var orphans = stateRows.Where(s => !int.TryParse(s.Key[prefix.Length..], out var id) || !liveIds.Contains(id)).ToList();
            foreach (var row in orphans) db.AppSettings.Remove(row);

            await db.SaveChangesAsync(ct);
        }
        catch (Exception ex)
        {
            // The scan is a scheduled side channel; a failure here must never break the renewal check.
            _logger.LogWarning(ex, "The expiring-soon webhook scan failed.");
        }
    }

    // The stored threshold trio; a missing or malformed value falls back to the default (rule 43).
    private static async Task<int[]> ReadThresholdsAsync(AppDbContext db, CancellationToken ct)
    {
        var raw = (await db.AppSettings.FindAsync(new object?[] { SettingKeys.CertExpiringThresholds }, ct))?.Value;
        if (string.IsNullOrWhiteSpace(raw)) return (int[])SettingKeys.DefaultThresholds.Clone();
        var parts = raw.Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        var values = new int[parts.Length];
        for (int i = 0; i < parts.Length; i++)
        {
            if (!int.TryParse(parts[i], out values[i])) return (int[])SettingKeys.DefaultThresholds.Clone();
        }
        return values;
    }

    // The shared shape of the issuance/renewal payloads (CI15-010): domain, result, error_message.
    private static Dictionary<string, object?> ResultData(string domain, bool success, string? errorMessage) =>
        new() { ["domain"] = domain, ["result"] = success ? "success" : "failed", ["error_message"] = errorMessage };

    // TryWrite on an unbounded channel cannot fail under normal operation; the guard keeps the
    // emit contract (never throws) true even after a completed queue.
    private void Enqueue(WebhookJob job)
    {
        if (!Queue.Writer.TryWrite(job))
            _logger.LogWarning("Webhook queue is closed; the {Event} event for {Target}#{Id} was dropped.", job.Event, job.TargetType, job.TargetId);
    }
}
