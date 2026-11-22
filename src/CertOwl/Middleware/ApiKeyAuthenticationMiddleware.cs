using System;
using System.Linq;
using System.Threading.Tasks;

namespace CertOwl.Middleware;

/// <summary>API KEY authentication middleware. Authenticates only /v1/api/* endpoints.</summary>
public class ApiKeyAuthenticationMiddleware
{
    private readonly RequestDelegate _next;
    private readonly ILogger<ApiKeyAuthenticationMiddleware> _logger;
    private readonly string[] _apiKeys;

    public ApiKeyAuthenticationMiddleware(RequestDelegate next, ILogger<ApiKeyAuthenticationMiddleware> logger, IConfiguration configuration)
    {
        _next = next;
        _logger = logger;

        var keysConfig = configuration["ApiKey:Keys"] ?? string.Empty;
        _apiKeys = keysConfig.Split(new[] { ',' }, StringSplitOptions.RemoveEmptyEntries)
                             .Select(k => k.Trim())
                             .ToArray();
    }

    public async Task InvokeAsync(HttpContext context)
    {
        var path = context.Request.Path;

        // The UsePathBase("/ui") further down strips the /ui prefix before routing, so /ui/v1/api/* also ends up at the
        // controllers; decide on the path with /ui stripped, otherwise prefixing /ui would bypass authentication.
        if (path.StartsWithSegments("/ui", out var rest))
            path = rest;

        // Only the API needs authentication; pages carry no data themselves—the pages fetch data by calling the API asynchronously with the API KEY
        if (path.StartsWithSegments("/v1/api"))
        {
            if (!TryAuthenticate(context))
            {
                context.Response.StatusCode = 401;
                context.Response.ContentType = "application/json";
                var response = new
                {
                    code = 401,
                    message = "[RCODE:AUTH_FAILED] authentication required.",
                    data = (object)null
                };
                var json = System.Text.Json.JsonSerializer.Serialize(response);
                await context.Response.WriteAsync(json);
                return;
            }
        }

        await _next(context);
    }

    private bool TryAuthenticate(HttpContext context)
    {
        // Try the X-API-Key header
        if (context.Request.Headers.TryGetValue("X-API-Key", out var apiKeyHeader) && IsKeyValid(apiKeyHeader[0]))
        {
            return true;
        }

        // Try the Authorization: Bearer {APIKEY} header
        var authHeader = context.Request.Headers.Authorization.ToString();
        if (authHeader.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase))
        {
            var bearerKey = authHeader.Substring(7);
            if (IsKeyValid(bearerKey))
            {
                return true;
            }
        }

        return false;
    }

    private bool IsKeyValid(string key)
    {
        if (string.IsNullOrWhiteSpace(key)) return false;
        return _apiKeys.Any(k => k == key);
    }
}
