using System.Text.Json;
using System.Text.Json.Serialization;
using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CertOwl.Controllers;

/// <summary>
/// Webhook configuration management (HI08): CRUD over the outbound push addresses. The signing
/// secret is stored encrypted (rule 44) and returned decrypted for editing (CI15-008); an empty
/// secret on update keeps the current one.
/// </summary>
[ApiController]
[Route("v1/api/webhook-configs")]
public class WebhookConfigsController : ControllerBase
{
    // Wire names of the enum members, as stored in the subscription list (rule 46).
    private static readonly JsonSerializerOptions EnumJson = new() { Converters = { new JsonStringEnumConverter() } };

    private readonly AppDbContext _db;
    private readonly ISecretCipher _cipher;
    private readonly ILogger<WebhookConfigsController> _logger;

    public WebhookConfigsController(AppDbContext db, ISecretCipher cipher, ILogger<WebhookConfigsController> logger)
    {
        _db = db;
        _cipher = cipher;
        _logger = logger;
    }

    // POST /v1/api/webhook-configs
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateOrUpdateWebhookConfigRequest dto)
    {
        var invalid = ValidateRequest(dto);
        if (invalid != null)
            return invalid;

        var entity = new WebhookConfig
        {
            Name = dto.Name.Trim(),
            Url = dto.Url.Trim(),
            Events = SerializeEvents(dto.Events),
            // Rule 44: an empty secret on create means "no signing".
            Secret = string.IsNullOrWhiteSpace(dto.Secret) ? string.Empty : _cipher.Encrypt(dto.Secret.Trim()),
            Enabled = dto.Enabled ?? true,
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
        _db.WebhookConfigs.Add(entity);
        await _db.SaveChangesAsync();
        _logger.LogInformation("Created WebhookConfig id={Id}", entity.Id);
        return CreatedAtAction(nameof(GetById), new { id = entity.Id }, new { code = "SUCCESS", message = "ok", data = MapToResponse(entity) });
    }

    // PUT /v1/api/webhook-configs/{id}
    [HttpPut("{id}")]
    public async Task<IActionResult> Update(int id, [FromBody] CreateOrUpdateWebhookConfigRequest dto)
    {
        var entity = await _db.WebhookConfigs.FindAsync(id);
        if (entity == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.WebhookConfigNotFound, "webhook config not found."), data = (object)null });

        var invalid = ValidateRequest(dto);
        if (invalid != null)
            return invalid;

        entity.Name = dto.Name.Trim();
        entity.Url = dto.Url.Trim();
        entity.Events = SerializeEvents(dto.Events);
        // Rule 44 / CI15-008: an empty secret on update means "keep the current one".
        if (!string.IsNullOrWhiteSpace(dto.Secret))
            entity.Secret = _cipher.Encrypt(dto.Secret.Trim());
        entity.Enabled = dto.Enabled ?? entity.Enabled;
        entity.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        _logger.LogInformation("Updated WebhookConfig id={Id}", id);
        return Ok(new { code = "SUCCESS", message = "ok", data = MapToResponse(entity) });
    }

    // GET /v1/api/webhook-configs
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int? page = null, [FromQuery] int? page_size = null)
    {
        // pagination is opt-in: no parameters -> the full list (HI08-003)
        var (paginate, pageNo, pageSize) = Pagination.Normalize(page, page_size);
        var total = await _db.WebhookConfigs.CountAsync();
        IQueryable<WebhookConfig> query = _db.WebhookConfigs.OrderByDescending(x => x.Id);
        if (paginate)
            query = query.Skip((pageNo - 1) * pageSize).Take(pageSize);
        var items = await query.ToListAsync();
        return Ok(new { code = "SUCCESS", message = "ok", data = new { items = items.Select(MapToResponse), total, page = paginate ? (int?)pageNo : null, page_size = paginate ? (int?)pageSize : null } });
    }

    // GET /v1/api/webhook-configs/{id}
    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(int id)
    {
        var entity = await _db.WebhookConfigs.FindAsync(id);
        if (entity == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.WebhookConfigNotFound, "webhook config not found."), data = (object)null });
        return Ok(new { code = "SUCCESS", message = "ok", data = MapToResponse(entity) });
    }

    // DELETE /v1/api/webhook-configs/{id}
    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(int id)
    {
        var entity = await _db.WebhookConfigs.FindAsync(id);
        if (entity == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.WebhookConfigNotFound, "webhook config not found."), data = (object)null });

        _db.WebhookConfigs.Remove(entity);
        await _db.SaveChangesAsync();
        _logger.LogInformation("Deleted WebhookConfig id={Id}", id);
        return Ok(new { code = "SUCCESS", message = "ok", data = (object)null });
    }

    // Shared validation of the create/update request; null when the request is valid.
    private IActionResult? ValidateRequest(CreateOrUpdateWebhookConfigRequest dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Name))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "name is required."), data = new { field = "name" } });
        if (string.IsNullOrWhiteSpace(dto.Url))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "url is required."), data = new { field = "url" } });
        // The delivery target must be an absolute http(s) URL; anything else can never be delivered.
        if (!Uri.TryCreate(dto.Url.Trim(), UriKind.Absolute, out var url)
            || (url.Scheme != Uri.UriSchemeHttp && url.Scheme != Uri.UriSchemeHttps))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.WebhookUrlInvalid, "the webhook URL must be an absolute http(s) URL."), data = new { field = "url" } });
        return null;
    }

    // The subscription list is stored as a JSON array of wire names; empty (or omitted) means
    // "all events" (rule 43), so an empty list is normalized to the empty string.
    private static string SerializeEvents(List<WebhookEventType>? events) =>
        events is null || events.Count == 0
            ? string.Empty
            : JsonSerializer.Serialize(events.Distinct().ToList(), EnumJson);

    // The response carries the decrypted secret for editing (CI15-008); empty means unsigned.
    private dynamic MapToResponse(WebhookConfig e) => new
    {
        e.Id,
        e.Name,
        e.Url,
        events = DeserializeEvents(e.Events),
        secret = _cipher.Decrypt(e.Secret),
        e.Enabled,
        e.CreatedAt,
        e.UpdatedAt,
    };

    private static List<WebhookEventType> DeserializeEvents(string eventsJson)
    {
        if (string.IsNullOrWhiteSpace(eventsJson)) return new List<WebhookEventType>();
        try
        {
            return JsonSerializer.Deserialize<List<WebhookEventType>>(eventsJson, EnumJson) ?? new List<WebhookEventType>();
        }
        catch (JsonException)
        {
            return new List<WebhookEventType>();
        }
    }
}

public record CreateOrUpdateWebhookConfigRequest(
    string Name,
    string Url,
    List<WebhookEventType>? Events = null,
    string? Secret = null,
    bool? Enabled = null
);
