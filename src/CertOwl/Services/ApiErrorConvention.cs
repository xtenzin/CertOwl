using Microsoft.AspNetCore.Mvc;

namespace CertOwl.Services;

/// <summary>
/// Makes every ASP.NET MVC 400 response follow the P1-08 unified shape instead of the default
/// ValidationProblemDetails. Without this, [ApiController] implicit-required binding failures
/// (non-nullable record parameters) short-circuit the actions' own reason-level checks.
/// Program.cs and the test fixtures must both register it so behavior matches.
/// </summary>
public static class ApiErrorConvention
{
    public static IServiceCollection AddUnifiedApiErrors(this IServiceCollection services)
    {
        services.Configure<ApiBehaviorOptions>(options =>
        {
            options.InvalidModelStateResponseFactory = context =>
            {
                string? key = null;
                foreach (var entry in context.ModelState)
                {
                    if (entry.Value?.Errors.Count > 0) { key = entry.Key; break; }
                }

                // A valid model key is a property name (optionally dotted path); JSON parse
                // failures report under JSON pointers like "$", which mean a malformed body.
                var name = key;
                if (name != null)
                {
                    var dot = name.LastIndexOf('.');
                    if (dot >= 0) name = name[(dot + 1)..];
                }
                if (string.IsNullOrEmpty(name) || !char.IsLetter(name[0]))
                    return new BadRequestObjectResult(new
                    {
                        code = 400,
                        message = Rcodes.Msg(Rcodes.BodyMalformed, "request body is missing or malformed."),
                        data = (object)null
                    });

                // data.field carries the wire (snake_case) name so clients key localization off it.
                var field = ToSnakeCase(char.ToLowerInvariant(name[0]) + name[1..]);
                return new BadRequestObjectResult(new
                {
                    code = 400,
                    message = Rcodes.Msg(Rcodes.FieldRequired, $"{field} is required."),
                    data = new { field }
                });
            };
        });
        return services;
    }

    private static string ToSnakeCase(string value)
    {
        var sb = new System.Text.StringBuilder();
        foreach (var c in value)
        {
            if (char.IsUpper(c))
            {
                if (sb.Length > 0) sb.Append('_');
                sb.Append(char.ToLowerInvariant(c));
            }
            else sb.Append(c);
        }
        return sb.ToString();
    }
}
