using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization;
using CertOwl.Core.Models;
using CertOwl.Data;
using Microsoft.EntityFrameworkCore;

namespace CertOwl.Services;

/// <summary>Wire form of one webhook message (rule 46, CI15-010): event, occurred_at, data.</summary>
/// <param name="Event">The event type; serialized as its wire name (e.g. CERT_EXPIRING).</param>
/// <param name="OccurredAt">When the event happened (UTC).</param>
/// <param name="Data">target_type, target_id plus the event-specific fields.</param>
internal record WebhookPayload(WebhookEventType Event, DateTime OccurredAt, Dictionary<string, object?> Data);

/// <summary>
/// Delivers queued webhook events (rules 43-45): each job is pushed to every enabled config that
/// subscribes to its event; a failed push is retried 3 times at 1/5/15-minute intervals; a config
/// that still fails after the last retry lands exactly one activity log entry. Delivery never
/// blocks or breaks the flow that emitted the event (CI14-002).
/// </summary>
public class WebhookDispatcher : BackgroundService
{
    // A webhook answer should be quick; the timeout only guards against a hung receiver.
    private static readonly HttpClient Http = new() { Timeout = TimeSpan.FromSeconds(15) };

    // The first push plus the 3 retries of rule 45, with the 1/5/15-minute waits between them.
    private static readonly TimeSpan[] RetryDelays = [TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15)];

    // Stored messages stay bounded, same clip convention as the rest of the project (rule 38).
    private const int MaxErrorChars = 300;

    // Snake_case wire names plus enum members as their declared wire names (rule 46).
    private static readonly JsonSerializerOptions PayloadJson = new()
    {
        PropertyNamingPolicy = JsonNamingPolicy.SnakeCaseLower,
        Converters = { new JsonStringEnumConverter() },
    };

    private readonly IServiceScopeFactory _scopeFactory;
    private readonly WebhookNotifier _notifier;
    private readonly ISecretCipher _secretCipher;
    private readonly ILogger<WebhookDispatcher> _logger;

    /// <summary>Delay function. Defaults to the real Task.Delay; tests inject a fake delay.</summary>
    private readonly Func<TimeSpan, CancellationToken, Task> _delay;

    /// <summary>Constructor for production use.</summary>
    /// <param name="scopeFactory">Scope factory; each delivery pass opens its own short-lived context.</param>
    /// <param name="notifier">The queue producer.</param>
    /// <param name="secretCipher">Decrypts the signing secrets at send time.</param>
    /// <param name="logger">Logger.</param>
    public WebhookDispatcher(IServiceScopeFactory scopeFactory, WebhookNotifier notifier, ISecretCipher cipher, ILogger<WebhookDispatcher> logger)
        : this(scopeFactory, notifier, cipher, logger, Task.Delay)
    {
    }

    /// <summary>Constructor with an injectable delay, letting tests exercise the retry schedule instantly.</summary>
    /// <param name="scopeFactory">Scope factory; each delivery pass opens its own short-lived context.</param>
    /// <param name="notifier">The queue producer.</param>
    /// <param name="cipher">Decrypts the signing secrets at send time.</param>
    /// <param name="logger">Logger.</param>
    /// <param name="delay">Delay function.</param>
    internal WebhookDispatcher(
        IServiceScopeFactory scopeFactory,
        WebhookNotifier notifier,
        ISecretCipher cipher,
        ILogger<WebhookDispatcher> logger,
        Func<TimeSpan, CancellationToken, Task> delay)
    {
        _scopeFactory = scopeFactory;
        _notifier = notifier;
        _secretCipher = cipher;
        _logger = logger;
        _delay = delay;
    }

    /// <summary>One subscriber of a job, snapshotted when the delivery starts.</summary>
    /// <param name="Name">Config name, for logs only.</param>
    /// <param name="Url">The address to push to.</param>
    /// <param name="Secret">The decrypted signing secret; empty means unsigned.</param>
    /// <param name="Succeeded">True once any attempt got a success answer; succeeded targets are never retried.</param>
    /// <param name="Failed">Why the last attempt failed; null after a success or before the first attempt.</param>
    private sealed class DeliveryTarget
    {
        public required string Name { get; init; }
        public required string Url { get; init; }
        public required string Secret { get; init; }
        public bool Succeeded { get; set; }
        public string? Failed { get; set; }
    }

    /// <summary>Starts the queue reader.</summary>
    /// <param name="stoppingToken">Shutdown token.</param>
    /// <returns>The reader task.</returns>
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        _logger.LogInformation("WebhookDispatcher started.");
        var reader = _notifier.Queue.Reader;
        try
        {
            while (await reader.WaitToReadAsync(stoppingToken))
            {
                while (reader.TryRead(out var job))
                {
                    // Every job gets its own delivery task so a job sitting in its retry schedule
                    // (up to 21 minutes) never stalls the queue; events are low-rate and the order
                    // between different events carries no semantics.
                    _ = Task.Run(() => DeliverAsync(job, stoppingToken), CancellationToken.None);
                }
            }
        }
        catch (OperationCanceledException)
        {
            // Shutdown: undelivered jobs and in-flight retries end here, which the best-effort
            // contract of rule 45 accepts (an in-memory queue does not survive a restart anyway).
        }
    }

    // One job against a snapshot of its subscribers: first push, then the rule-45 retry schedule;
    // every config still failing after the last attempt lands one activity log entry.
    private async Task DeliverAsync(WebhookJob job, CancellationToken ct)
    {
        try
        {
            var targets = await LoadTargetsAsync(job, ct);
            if (targets.Count == 0) return;

            var data = new Dictionary<string, object?>
            {
                ["target_type"] = job.TargetType,
                ["target_id"] = job.TargetId,
            };
            foreach (var (key, value) in job.Data) data[key] = value;
            var body = JsonSerializer.SerializeToUtf8Bytes(new WebhookPayload(job.Event, job.OccurredAt, data), PayloadJson);

            var totalAttempts = RetryDelays.Length + 1;
            for (var attempt = 1; attempt <= totalAttempts; attempt++)
            {
                foreach (var target in targets.Where(x => !x.Succeeded).ToList())
                {
                    var error = await TryPostAsync(target, body, ct);
                    target.Succeeded = error == null;
                    target.Failed = error;
                }
                if (targets.All(x => x.Succeeded)) return; // everyone is through
                if (attempt < totalAttempts) await _delay(RetryDelays[attempt - 1], ct);
            }

            foreach (var target in targets.Where(x => !x.Succeeded))
            {
                await WriteFailureLogAsync(job, target, ct);
            }
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            // Shutdown cut the retry schedule short; nothing durable is owed (rule 45 is best effort).
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Webhook delivery for {Event} on {Target}#{Id} threw.", job.Event, job.TargetType, job.TargetId);
        }
    }

    // The enabled configs subscribing to the job, snapshotted once per delivery. A config edited
    // or disabled mid-retry keeps receiving the current job — the next event already sees the new state.
    private async Task<List<DeliveryTarget>> LoadTargetsAsync(WebhookJob job, CancellationToken ct)
    {
        using var scope = _scopeFactory.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var rows = await db.WebhookConfigs.AsNoTracking().Where(c => c.Enabled).ToListAsync(ct);
        var targets = new List<DeliveryTarget>();
        foreach (var row in rows)
        {
            if (!Subscribes(row.Events, job.Event)) continue;
            string secret;
            try
            {
                secret = _secretCipher.Decrypt(row.Secret);
            }
            catch (Exception ex)
            {
                // An unreadable secret must not take the whole job down; this config is skipped.
                _logger.LogWarning(ex, "Webhook config {Id} ({Name}) has an unreadable signing secret; skipped for this delivery.", row.Id, row.Name);
                continue;
            }
            targets.Add(new DeliveryTarget { Name = row.Name, Url = row.Url, Secret = secret });
        }
        return targets;
    }

    // True when the stored subscription list carries the event; an empty (or unreadable) list
    // subscribes to everything — over-notifying is safer than silence for a hand-edited row.
    internal static bool Subscribes(string eventsJson, WebhookEventType eventType)
    {
        if (string.IsNullOrWhiteSpace(eventsJson)) return true;
        try
        {
            var list = JsonSerializer.Deserialize<List<WebhookEventType>>(eventsJson, PayloadJson);
            return list is null || list.Contains(eventType);
        }
        catch (JsonException)
        {
            return true;
        }
    }

    // One POST returning null on success or the failure reason; the signature binds the per-attempt timestamp to the stable body (rule 44):
    // X-CertOwl-Timestamp carries the unix seconds, X-CertOwl-Signature the base64 HMAC-SHA256
    // of "<timestamp>.<body>" under the config's plaintext secret.
    private async Task<string?> TryPostAsync(DeliveryTarget target, byte[] body, CancellationToken ct)
    {
        try
        {
            if (!Uri.TryCreate(target.Url, UriKind.Absolute, out var uri) ||
                (uri.Scheme != Uri.UriSchemeHttp && uri.Scheme != Uri.UriSchemeHttps))
            {
                return $"invalid url '{target.Url}'.";
            }

            using var request = new HttpRequestMessage(HttpMethod.Post, uri);
            request.Content = new ByteArrayContent(body);
            request.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue("application/json");
            if (!string.IsNullOrEmpty(target.Secret))
            {
                var timestamp = DateTimeOffset.UtcNow.ToUnixTimeSeconds().ToString();
                var payload = Encoding.UTF8.GetBytes(timestamp + ".");
                var signed = new byte[payload.Length + body.Length];
                Buffer.BlockCopy(payload, 0, signed, 0, payload.Length);
                Buffer.BlockCopy(body, 0, signed, payload.Length, body.Length);
                using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes(target.Secret));
                request.Headers.TryAddWithoutValidation("X-CertOwl-Timestamp", timestamp);
                request.Headers.TryAddWithoutValidation("X-CertOwl-Signature", Convert.ToBase64String(hmac.ComputeHash(signed)));
            }

            using var response = await Http.SendAsync(request, ct);
            return response.IsSuccessStatusCode
                ? null
                : $"HTTP {(int)response.StatusCode} {response.ReasonPhrase}";
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested)
        {
            throw;
        }
        catch (Exception ex)
        {
            return ex.Message;
        }
    }

    // Rule 45: the final failure lands in the activity log and nowhere else; the event's own
    // target stays the log target so the entry sits with the entity it belongs to.
    private async Task WriteFailureLogAsync(WebhookJob job, DeliveryTarget target, CancellationToken ct)
    {
        try
        {
            using var scope = _scopeFactory.CreateScope();
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.ActivityLogs.Add(new ActivityLog
            {
                TargetType = job.TargetType,
                TargetId = job.TargetId,
                ActionType = "WebhookPush",
                Detail = JsonSerializer.Serialize(new { url = target.Url, @event = job.Event, attempts = RetryDelays.Length + 1 }, PayloadJson),
                Result = "Failure",
                ErrorMessage = Clip(target.Failed ?? "delivery failed."),
                CreatedAt = DateTime.UtcNow,
            });
            await db.SaveChangesAsync(ct);
            _logger.LogWarning("Webhook push to {Url} for {Event} finally failed: {Error}", target.Url, job.Event, target.Failed);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Failed to write the webhook delivery-failure activity log.");
        }
    }

    private static string Clip(string text) => text.Length <= MaxErrorChars ? text : text[..MaxErrorChars] + "...";
}
