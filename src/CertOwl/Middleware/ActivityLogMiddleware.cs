using System.Threading.Tasks;
using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Services;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Logging;

namespace CertOwl.Middleware;

/// <summary>Middleware that automatically records request activity logs.</summary>
public class ActivityLogMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ActivityLogMiddleware> _logger;

    public ActivityLogMiddleware(RequestDelegate next, ILogger<ActivityLogMiddleware> logger)
    {
        _next = next;
        _logger = logger;
    }

    public async Task InvokeAsync(HttpContext context)
    {
        try
        {
            await _next(context);
        }
        finally
        {
            // Static assets and their 404 probes (source maps, icons, browser devtools probes, etc.) are not activity
            // and stay out of the log; API requests, however, are force-recorded by path—when the auth middleware
            // short-circuits with 401 the endpoint is not resolved yet, and those are exactly the bogus-key attempts admins watch for.
            var apiPath = context.Request.Path;
            if (apiPath.StartsWithSegments("/ui", out var rest)) apiPath = rest;
            var shouldRecord = context.GetEndpoint() is not null || apiPath.StartsWithSegments("/v1/api");
            if (shouldRecord) await RecordAsync(context);
        }
    }

    /// <summary>Writes one activity log entry.</summary>
    private async Task RecordAsync(HttpContext context)
    {
        var endpoint = context.GetEndpoint()?.DisplayName;
        if (string.IsNullOrEmpty(endpoint)) endpoint = "No endpoint";
        var ip = context.Connection.RemoteIpAddress?.ToString();
        if (string.IsNullOrEmpty(ip)) ip = "unknown";
        // Display the IPv6 loopback address uniformly as 127.0.0.1
        if (ip == "::1") ip = "127.0.0.1";
        var log = new ActivityLog
        {
            ActionType = $"{context.Request.Method} {context.Request.Path}",
            Detail = $"Status: {context.Response.StatusCode}, Endpoint: {endpoint}",
            Result = context.Response.StatusCode >= 400 ? "Failure" : "Success",
            ErrorMessage = context.Response.StatusCode >= 500 ? "Server error" : null,
            IpAddress = ip,
            ApiKeyMask = DataMask.MaskApiKey(ExtractKey(context)),
            CreatedAt = DateTime.UtcNow
        };

        // Write to the database asynchronously without blocking the response
        using var scope = context.RequestServices.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        db.ActivityLogs.Add(log);
        await db.SaveChangesAsync();

        _logger.LogInformation("Activity log recorded: {Action} {Result}", log.ActionType, log.Result);
    }

    /// <summary>Gets the raw API KEY carried by the request (used only for masking; never persisted or echoed back): X-API-Key first, then Bearer.</summary>
    private static string? ExtractKey(HttpContext context)
    {
        if (context.Request.Headers.TryGetValue("X-API-Key", out var header) && !string.IsNullOrWhiteSpace(header[0]))
            return header[0];
        var auth = context.Request.Headers.Authorization.ToString();
        return auth.StartsWith("Bearer ", System.StringComparison.OrdinalIgnoreCase) ? auth[7..] : null;
    }
}
