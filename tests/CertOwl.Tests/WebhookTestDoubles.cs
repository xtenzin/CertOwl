using CertOwl.Core.Models;
using CertOwl.Services;
using Microsoft.Extensions.DependencyInjection;

namespace CertOwl.Tests;

/// <summary>
/// Recording-only notifier for host tests that do not verify delivery: every emission is
/// captured as a job and nothing is queued for a dispatcher.
/// </summary>
public sealed class RecordingWebhookNotifier : IWebhookNotifier
{
    /// <summary>Jobs emitted so far, in emission order.</summary>
    public List<WebhookJob> Jobs { get; } = new();

    public void NotifyCertExpiring(int domainId, string domain, DateTime expiresAt, int daysLeft) =>
        Jobs.Add(new(WebhookEventType.CertExpiring, "domain", domainId,
            new Dictionary<string, object?> { ["domain"] = domain, ["expires_at"] = expiresAt, ["days_left"] = daysLeft },
            DateTime.UtcNow));

    public void NotifyCertIssued(int domainId, string domain) =>
        Jobs.Add(new(WebhookEventType.CertIssued, "domain", domainId,
            new Dictionary<string, object?> { ["domain"] = domain, ["result"] = "success", ["error_message"] = null },
            DateTime.UtcNow));

    public void NotifyCertIssueFailed(int domainId, string domain, string? errorMessage) =>
        Jobs.Add(new(WebhookEventType.CertIssueFailed, "domain", domainId,
            new Dictionary<string, object?> { ["domain"] = domain, ["result"] = "failed", ["error_message"] = errorMessage },
            DateTime.UtcNow));

    public void NotifyCertRenewed(int domainId, string domain) =>
        Jobs.Add(new(WebhookEventType.CertRenewed, "domain", domainId,
            new Dictionary<string, object?> { ["domain"] = domain, ["result"] = "success", ["error_message"] = null },
            DateTime.UtcNow));

    public void NotifyCertRenewFailed(int domainId, string domain, string? errorMessage) =>
        Jobs.Add(new(WebhookEventType.CertRenewFailed, "domain", domainId,
            new Dictionary<string, object?> { ["domain"] = domain, ["result"] = "failed", ["error_message"] = errorMessage },
            DateTime.UtcNow));

    public void NotifyDdnsUpdated(int recordId, string domain, string? ip) =>
        Jobs.Add(new(WebhookEventType.DdnsUpdated, "ddns_record", recordId,
            new Dictionary<string, object?> { ["domain"] = domain, ["ip"] = ip, ["result"] = "success" },
            DateTime.UtcNow));

    public void NotifyDdnsUpdateFailed(int recordId, string domain, string? ip) =>
        Jobs.Add(new(WebhookEventType.DdnsUpdateFailed, "ddns_record", recordId,
            new Dictionary<string, object?> { ["domain"] = domain, ["ip"] = ip, ["result"] = "failed" },
            DateTime.UtcNow));

    public void NotifyIpSourceFetchFailed(int sourceId, string sourceName, int consecutiveFailures, string? lastError) =>
        Jobs.Add(new(WebhookEventType.IpSourceFetchFailed, "ip_source", sourceId,
            new Dictionary<string, object?>
            {
                ["ip_source_name"] = sourceName,
                ["consecutive_failures"] = consecutiveFailures,
                ["last_error"] = lastError,
            },
            DateTime.UtcNow));

    public Task ScanCertExpiringAsync(CancellationToken ct = default) => Task.CompletedTask;
}

/// <summary>DI helpers wiring the R3 services into the minimal test hosts.</summary>
public static class WebhookTestServiceExtensions
{
    /// <summary>Registers a recording notifier as the single IWebhookNotifier instance.</summary>
    public static IServiceCollection AddRecordingWebhookNotifier(this IServiceCollection services)
    {
        services.AddSingleton<IWebhookNotifier>(_ => new RecordingWebhookNotifier());
        return services;
    }

    /// <summary>Registers the log-retention services ActivityLogsController needs.</summary>
    public static IServiceCollection AddLogRetentionServices(this IServiceCollection services)
    {
        services.AddScoped<AppSettingService>();
        services.AddScoped<ActivityLogCleanupService>();
        return services;
    }
}
