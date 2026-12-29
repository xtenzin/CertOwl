using System.Text.Json;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using CertOwl.Data;
using Microsoft.EntityFrameworkCore;

namespace CertOwl.Services;

/// <summary>Execution modes of one DDNS run; carried by the activity log detail and the operation result (ML02-010).</summary>
public static class DdnsActionTypes
{
    /// <summary>The scheduled background run; always the non-overwriting mode (rule 32).</summary>
    public const string Auto = "auto";

    /// <summary>A run triggered from the execution dialog; may carry the overwrite mode.</summary>
    public const string Manual = "manual";
}

/// <summary>Outcome of one DDNS execution run; the controller maps it onto DdnsOperationResultDto.</summary>
/// <param name="Domain">The DDNS domain the run targeted; empty when the record was not found.</param>
/// <param name="RecordId">The DDNS record id; null when the record was not found.</param>
/// <param name="ActionType">One of <see cref="DdnsActionTypes.Auto"/> or <see cref="DdnsActionTypes.Manual"/>.</param>
/// <param name="Result">SUCCESS or FAILED; a failed run still answers HTTP 200 (HI06-006).</param>
/// <param name="ErrorMessage">Why the run failed; null on success.</param>
public record DdnsOperationResult(string Domain, int? RecordId, string ActionType, DdnsUpdateResult Result, string? ErrorMessage)
{
    /// <summary>True when the run succeeded.</summary>
    public bool Success => Result == DdnsUpdateResult.Success;
}

/// <summary>
/// Executes one DDNS update (rules 23, 26, 32): fetches the current public IP from the record's
/// IP source, then reconciles the cloud record adaptively — create when the name carries no
/// record, update in place when only the target type exists, and on conflicting types either
/// record the failure and leave the cloud untouched (scheduled runs) or delete everything and
/// recreate the target record (manual overwrite). Every eventful run writes an activity log
/// entry (rules 27, 35); a scheduled run skipped on an unchanged IP only moves the last-run
/// heartbeat (rules 35, 36); the record's snapshot fields are refreshed on success (rule 30).
/// </summary>
public class DdnsService
{
    // What a run ended with; drives the snapshot update and names the outcome in the activity log.
    private enum RunKind
    {
        /// <summary>The local IP cache short-circuited the run; nothing was sent to the cloud.</summary>
        Skipped,

        /// <summary>The cloud record already carried exactly the current IP; nothing was written.</summary>
        Unchanged,

        /// <summary>The target record was created.</summary>
        Created,

        /// <summary>The target record was updated in place.</summary>
        Updated,

        /// <summary>Every record under the name was deleted and the target record recreated.</summary>
        Overwritten,

        /// <summary>The run failed; the error message carries the reason.</summary>
        Failed,
    }

    /// <summary>One run's verdict, before the snapshot and the activity log are written.</summary>
    /// <param name="Kind">How the run ended.</param>
    /// <param name="Ip">The fetched IP; null when the run failed before resolving one.</param>
    /// <param name="ErrorMessage">The failure reason; null on success.</param>
    private sealed record RunOutcome(RunKind Kind, string? Ip, string? ErrorMessage)
    {
        /// <summary>True when the run succeeded.</summary>
        public bool Success => Kind != RunKind.Failed;
    }

    // Provider exception messages can carry request dumps; the snapshot and the log keep them bounded.
    private const int MaxErrorChars = 300;

    private readonly AppDbContext _db;
    private readonly IpSourceService _ipSourceService;
    private readonly IPlatformRegistry _registry;
    private readonly ISecretCipher _secretCipher;
    private readonly IWebhookNotifier _webhook;
    private readonly ILogger<DdnsService> _logger;

    /// <summary>Constructor.</summary>
    /// <param name="db">Database context.</param>
    /// <param name="ipSourceService">Fetches and parses the current public IP.</param>
    /// <param name="registry">Platform registry; resolves the record operator by provider type.</param>
    /// <param name="secretCipher">Decrypts the DNS credential secret at call time.</param>
    /// <param name="webhook">Emits the DDNS outcome events (rule 43).</param>
    /// <param name="logger">Logger.</param>
    public DdnsService(AppDbContext db, IpSourceService ipSourceService, IPlatformRegistry registry, ISecretCipher secretCipher, IWebhookNotifier webhook, ILogger<DdnsService> logger)
    {
        _db = db;
        _ipSourceService = ipSourceService;
        _registry = registry;
        _secretCipher = secretCipher;
        _webhook = webhook;
        _logger = logger;
    }

    /// <summary>
    /// Runs one DDNS update for the given record, then persists the record's snapshot and the
    /// activity log in a single save. A failed run still returns a result (rule 26): the reason
    /// travels with it and the next cycle retries.
    /// </summary>
    /// <param name="recordId">The DDNS record id.</param>
    /// <param name="overwrite">The overwrite mode (rule 32); only the manual run uses it.</param>
    /// <param name="actionType"><see cref="DdnsActionTypes.Auto"/> or <see cref="DdnsActionTypes.Manual"/>.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The run outcome.</returns>
    public async Task<DdnsOperationResult> ExecuteAsync(int recordId, bool overwrite, string actionType, CancellationToken ct = default)
    {
        var record = await _db.DdnsRecords.FirstOrDefaultAsync(r => r.Id == recordId, ct);
        if (record == null)
            return new DdnsOperationResult(string.Empty, null, actionType, DdnsUpdateResult.Failed, "DDNS record not found.");

        var run = await RunAsync(record, overwrite, actionType, ct);

        // Rule 36: every scheduled check moves the heartbeat, a skipped run included.
        if (actionType == DdnsActionTypes.Auto)
            record.LastRunAt = DateTime.UtcNow;

        // Snapshot (rules 23, 26, 30): a run that wrote to the cloud moves CurrentIp and
        // LastUpdatedAt; a skipped or unchanged run leaves them alone; a failed run only records
        // the reason, so the last known good IP survives into the next cycle.
        if (run.Kind != RunKind.Skipped)
        {
            if (run.Success)
            {
                if (run.Kind is RunKind.Created or RunKind.Updated or RunKind.Overwritten)
                {
                    record.CurrentIp = run.Ip ?? record.CurrentIp;
                    record.LastUpdatedAt = DateTime.UtcNow;
                }
                record.LastResult = DdnsEnumMap.ResultToDb(DdnsUpdateResult.Success);
                record.LastErrorMessage = string.Empty;
            }
            else
            {
                record.LastResult = DdnsEnumMap.ResultToDb(DdnsUpdateResult.Failed);
                record.LastErrorMessage = Clip(run.ErrorMessage ?? "unknown error");
            }
            record.UpdatedAt = DateTime.UtcNow;
        }

        // Rule 35: a scheduled run skipped on an unchanged IP is not an event — the heartbeat
        // above carries its visibility. Failures, manual runs and real cloud writes log as before.
        var quietSkip = actionType == DdnsActionTypes.Auto && run.Kind == RunKind.Skipped;
        if (!quietSkip)
        {
            // Activity log (rules 26, 27): every eventful run lands with its outcome.
            _db.ActivityLogs.Add(new ActivityLog
            {
                TargetType = "ddns_record",
                TargetId = record.Id,
                ActionType = "DdnsUpdate",
                Detail = JsonSerializer.Serialize(new
                {
                    domain = record.Domain,
                    action_type = actionType,
                    outcome = run.Kind.ToString().ToLowerInvariant(),
                    ip = run.Ip,
                    overwrite,
                }),
                Result = run.Success ? "Success" : "Failure",
                ErrorMessage = run.ErrorMessage,
                CreatedAt = DateTime.UtcNow,
            });
        }
        await _db.SaveChangesAsync(ct);

        // Rule 43: only real cloud events are pushed — a record written to the cloud or a failed
        // run; a skipped or unchanged run is not an event, keeping the same boundary as rule 35.
        if (run.Kind is RunKind.Created or RunKind.Updated or RunKind.Overwritten)
            _webhook.NotifyDdnsUpdated(record.Id, record.Domain, run.Ip);
        else if (run.Kind == RunKind.Failed)
            _webhook.NotifyDdnsUpdateFailed(record.Id, record.Domain, run.Ip);

        _logger.LogInformation("DDNS {Action} run for {Domain}: {Outcome}", actionType, record.Domain, run.Kind);
        return new DdnsOperationResult(record.Domain, record.Id, actionType, run.Success ? DdnsUpdateResult.Success : DdnsUpdateResult.Failed, run.ErrorMessage);
    }

    // The reconciliation itself: fetch, compare, then create/update/overwrite/conflict per rule 32.
    private async Task<RunOutcome> RunAsync(DdnsRecord record, bool overwrite, string actionType, CancellationToken ct)
    {
        // Related entities load detached: the decrypted secret below must never be written back.
        var source = await _db.PublicIpSources.AsNoTracking().FirstOrDefaultAsync(s => s.Id == record.IpSourceId, ct);
        if (source == null)
            return new RunOutcome(RunKind.Failed, null, $"ip source {record.IpSourceId} no longer exists.");
        var credential = await _db.DnsAuthConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == record.DnsAuthConfigId, ct);
        if (credential == null)
            return new RunOutcome(RunKind.Failed, null, $"dns credential config {record.DnsAuthConfigId} no longer exists.");
        credential.AccessKeySecret = _secretCipher.Decrypt(credential.AccessKeySecret);

        // The target record type follows the source's declared address family.
        if (!DdnsEnumMap.TryFamilyFromDb(source.AddressFamily, out var family))
            return new RunOutcome(RunKind.Failed, null, $"ip source '{source.Name}' has an unknown address family '{source.AddressFamily}'.");
        var targetType = family == AddressFamily.Ipv4 ? "A" : "AAAA";

        // The current public IP (rules 21, 24, 34: fetch — a manual run bypasses the short-lived
        // source cache — then the built-in parse rule).
        var outcome = await _ipSourceService.FetchCurrentAsync(source, actionType == DdnsActionTypes.Manual, ct);
        if (outcome.ErrorMessage != null || outcome.Ip == null || outcome.AddressFamily == null)
            return new RunOutcome(RunKind.Failed, null, outcome.ErrorMessage ?? "failed to fetch the current public IP.");
        var ip = outcome.Ip;
        if (outcome.AddressFamily != family)
            return new RunOutcome(RunKind.Failed, ip,
                $"the parsed IP {ip} is {DdnsEnumMap.FamilyToWire(outcome.AddressFamily.Value)} but the source declares {DdnsEnumMap.FamilyToWire(family)}.");

        // Rule 23 local cache: a scheduled run whose IP did not change and whose last run
        // succeeded needs no cloud call. A failed last run is always retried (rule 26), and a
        // manual run always reconciles, so the execution dialog can correct the cloud state.
        if (actionType == DdnsActionTypes.Auto
            && DdnsEnumMap.TryResultFromDb(record.LastResult, out var last) && last == DdnsUpdateResult.Success
            && record.CurrentIp.Length > 0 && ip == record.CurrentIp)
            return new RunOutcome(RunKind.Skipped, ip, null);

        if (!_registry.TryGet<IDnsRecordOperator>(credential.ProviderType, out var op))
            return new RunOutcome(RunKind.Failed, ip, $"provider '{credential.ProviderType}' has no DDNS record operator.");

        try
        {
            var rows = await op.ListRecordsAsync(record.Domain, record.Domain, credential, ct);
            var target = rows.Where(r => string.Equals(r.Type, targetType, StringComparison.OrdinalIgnoreCase)).ToList();
            var others = rows.Where(r => !string.Equals(r.Type, targetType, StringComparison.OrdinalIgnoreCase)).ToList();

            if (overwrite)
            {
                // Rule 32 manual correction: delete everything first, then add the target record —
                // delete-then-add propagates faster than an in-place update.
                foreach (var row in rows)
                    await op.DeleteRecordAsync(record.Domain, record.Domain, row.Id, credential, ct);
                await op.CreateRecordAsync(record.Domain, record.Domain, targetType, new[] { ip }, credential, record.Description, ct);
                return new RunOutcome(RunKind.Overwritten, ip, null);
            }
            if (others.Count > 0)
            {
                // Rule 32: never overwrite automatically; record the reason, leave the cloud untouched.
                var types = string.Join(", ", others.Select(r => r.Type).Distinct().OrderBy(t => t, StringComparer.Ordinal));
                return new RunOutcome(RunKind.Failed, ip,
                    $"cloud record carries other type(s) [{types}] besides {targetType}; run manually with overwrite to correct.");
            }
            if (target.Count == 0)
            {
                await op.CreateRecordAsync(record.Domain, record.Domain, targetType, new[] { ip }, credential, record.Description, ct);
                return new RunOutcome(RunKind.Created, ip, null);
            }
            if (target.Count == 1 && target[0].Values.Count == 1 && target[0].Values[0] == ip)
                return new RunOutcome(RunKind.Unchanged, ip, null); // rule 23: the cloud already matches
            await op.UpdateRecordAsync(record.Domain, record.Domain, targetType, target[0].Id, new[] { ip }, credential, record.Description, ct);
            foreach (var extra in target.Skip(1))
                await op.DeleteRecordAsync(record.Domain, record.Domain, extra.Id, credential, ct);
            return new RunOutcome(RunKind.Updated, ip, null);
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception e)
        {
            return new RunOutcome(RunKind.Failed, ip, e.Message);
        }
    }

    // Keeps the snapshot and the log bounded; provider messages can carry long request dumps.
    private static string Clip(string text) => text.Length <= MaxErrorChars ? text : text[..MaxErrorChars] + "...";
}
