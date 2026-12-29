using System.Text.Json;
using CertOwl.Core;
using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CertOwl.Controllers;

/// <summary>
/// DDNS record management (HI06): CRUD plus the manual trigger that runs one resolution
/// (optionally in the overwrite mode). Business logs of the record lifecycle (rule 27) are
/// written here with the generic target association; run outcomes are logged by DdnsService.
/// </summary>
[ApiController]
[Route("v1/api/ddns-records")]
public class DdnsRecordsController : ControllerBase
{
    // The update interval floor (rule 23).
    private const int MinIntervalSeconds = 10;

    private readonly AppDbContext _db;
    private readonly DdnsService _ddnsService;
    private readonly ILogger<DdnsRecordsController> _logger;

    public DdnsRecordsController(AppDbContext db, DdnsService ddnsService, ILogger<DdnsRecordsController> logger)
    {
        _db = db;
        _ddnsService = ddnsService;
        _logger = logger;
    }

    // POST /v1/api/ddns-records
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateOrUpdateDdnsRecordRequest dto)
    {
        var invalid = await ValidateRequestAsync(dto, excludeId: null);
        if (invalid != null)
            return invalid;

        var entity = new DdnsRecord
        {
            Domain = dto.Domain.Trim(),
            DnsAuthConfigId = dto.DnsAuthConfigId,
            IpSourceId = dto.IpSourceId,
            UpdateIntervalSeconds = dto.UpdateIntervalSeconds ?? 600,
            Enabled = dto.Enabled ?? true,
            Description = DnsRecordDescription.Clip(dto.Description, null),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
        _db.DdnsRecords.Add(entity);
        await _db.SaveChangesAsync(); // the id only exists after the insert; the log follows
        WriteLog("Create", entity);
        await _db.SaveChangesAsync();
        _logger.LogInformation("Created DdnsRecord id={Id} ({Domain})", entity.Id, entity.Domain);
        return CreatedAtAction(nameof(GetById), new { id = entity.Id }, new { code = "SUCCESS", message = "ok", data = MapToResponse(entity, await FamilyOfAsync(entity.IpSourceId)) });
    }

    // PUT /v1/api/ddns-records/{id}
    [HttpPut("{id}")]
    public async Task<IActionResult> Update(int id, [FromBody] CreateOrUpdateDdnsRecordRequest dto)
    {
        var entity = await _db.DdnsRecords.FindAsync(id);
        if (entity == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.DdnsRecordNotFound, "ddns record not found."), data = (object)null });

        var invalid = await ValidateRequestAsync(dto, excludeId: id);
        if (invalid != null)
            return invalid;

        entity.Domain = dto.Domain.Trim();
        entity.DnsAuthConfigId = dto.DnsAuthConfigId;
        entity.IpSourceId = dto.IpSourceId;
        entity.UpdateIntervalSeconds = dto.UpdateIntervalSeconds ?? entity.UpdateIntervalSeconds;
        entity.Enabled = dto.Enabled ?? entity.Enabled;
        // An explicit description replaces the stored one; an omitted field keeps it (rule 33).
        if (dto.Description != null)
            entity.Description = DnsRecordDescription.Clip(dto.Description, null);
        entity.UpdatedAt = DateTime.UtcNow;
        WriteLog("Update", entity); // the id is known: entity change and log land in one save
        await _db.SaveChangesAsync();
        _logger.LogInformation("Updated DdnsRecord id={Id} ({Domain})", id, entity.Domain);
        return Ok(new { code = "SUCCESS", message = "ok", data = MapToResponse(entity, await FamilyOfAsync(entity.IpSourceId)) });
    }

    // GET /v1/api/ddns-records
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int? page = null, [FromQuery] int? page_size = null)
    {
        // pagination is opt-in: no parameters -> the full list (HI06-003)
        var (paginate, pageNo, pageSize) = Pagination.Normalize(page, page_size);
        var total = await _db.DdnsRecords.CountAsync();
        IQueryable<DdnsRecord> query = _db.DdnsRecords.OrderByDescending(x => x.Id);
        if (paginate)
            query = query.Skip((pageNo - 1) * pageSize).Take(pageSize);
        var items = await query.ToListAsync();
        // One lookup for every referenced source, so the list does not query per record.
        var families = await _db.PublicIpSources.ToDictionaryAsync(s => s.Id, s => s.AddressFamily);
        var mapped = items.Select(e => MapToResponse(e, families.TryGetValue(e.IpSourceId, out var f) ? f : null)).ToList();
        return Ok(new { code = "SUCCESS", message = "ok", data = new { items = mapped, total, page = paginate ? (int?)pageNo : null, page_size = paginate ? (int?)pageSize : null } });
    }

    // GET /v1/api/ddns-records/{id}
    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(int id)
    {
        var entity = await _db.DdnsRecords.FindAsync(id);
        if (entity == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.DdnsRecordNotFound, "ddns record not found."), data = (object)null });
        return Ok(new { code = "SUCCESS", message = "ok", data = MapToResponse(entity, await FamilyOfAsync(entity.IpSourceId)) });
    }

    // DELETE /v1/api/ddns-records/{id}
    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(int id)
    {
        var entity = await _db.DdnsRecords.FindAsync(id);
        if (entity == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.DdnsRecordNotFound, "ddns record not found."), data = (object)null });
        _db.DdnsRecords.Remove(entity);
        WriteLog("Delete", entity); // the id is known: removal and log land in one save
        await _db.SaveChangesAsync();
        _logger.LogInformation("Deleted DdnsRecord id={Id} ({Domain})", id, entity.Domain);
        return Ok(new { code = "SUCCESS", message = "ok", data = (object)null });
    }

    // POST /v1/api/ddns-records/{id}/trigger
    /// <summary>Runs one resolution manually; a failed run still answers 200 with the reason in the body (HI06-006).</summary>
    [HttpPost("{id}/trigger")]
    public async Task<IActionResult> Trigger(int id, [FromBody] DdnsTriggerRequest? dto = null)
    {
        var exists = await _db.DdnsRecords.AnyAsync(r => r.Id == id);
        if (!exists)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.DdnsRecordNotFound, "ddns record not found."), data = (object)null });

        var result = await _ddnsService.ExecuteAsync(id, dto?.Overwrite ?? false, DdnsActionTypes.Manual, HttpContext.RequestAborted);
        // The run outcome travels in the body even when it failed (HI06-006): HTTP 200, code=SUCCESS.
        return Ok(new
        {
            code = "SUCCESS",
            message = "ok",
            data = new
            {
                domain = result.Domain,
                action_type = result.ActionType,
                result = result.Result,
                error_message = result.ErrorMessage,
            },
        });
    }

    // Shared validation of the create/update request; null when the request is valid.
    private async Task<IActionResult?> ValidateRequestAsync(CreateOrUpdateDdnsRecordRequest dto, int? excludeId)
    {
        if (!IsValidDdnsDomain(dto.Domain))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.DdnsDomainInvalid, "the ddns domain must be a full domain with at least two levels; wildcards are not allowed."), data = new { field = "domain" } });
        if (!await _db.DnsAuthConfigs.AnyAsync(c => c.Id == dto.DnsAuthConfigId))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.DnsConfigNotFound, "dns auth config not found."), data = new { field = "dns_auth_config_id" } });
        if (!await _db.PublicIpSources.AnyAsync(s => s.Id == dto.IpSourceId))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.IpSourceRefNotFound, "the referenced ip source does not exist."), data = new { field = "ip_source_id" } });
        var interval = dto.UpdateIntervalSeconds ?? 600;
        if (interval < MinIntervalSeconds)
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.DdnsIntervalInvalid, "the ddns update interval cannot be less than 10 seconds."), data = new { field = "update_interval_seconds" } });
        if (dto.Description != null && dto.Description.Trim().Length > DnsRecordDescription.LocalLimit)
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.DdnsDescriptionTooLong, $"the description cannot exceed {DnsRecordDescription.LocalLimit} characters."), data = new { field = "description" } });
        var domain = dto.Domain.Trim();
        if (await _db.DdnsRecords.AnyAsync(r => r.Domain == domain && (!excludeId.HasValue || r.Id != excludeId.Value)))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.DdnsDomainExists, "the domain already has a ddns record."), data = new { field = "domain" } });
        return null;
    }

    // Rule 25: a full domain with at least two levels; subdomains allowed; wildcards not allowed.
    internal static bool IsValidDdnsDomain(string? domain)
    {
        if (string.IsNullOrWhiteSpace(domain))
            return false;
        var text = domain.Trim().TrimEnd('.');
        if (text.Contains('*'))
            return false;
        var labels = text.Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length < 2)
            return false;
        return labels.All(l => l.Length <= 63 && l.All(c => char.IsLetterOrDigit(c) || c == '-'));
    }

    // Writes one business activity log entry for a record lifecycle operation (rule 27); the
    // caller saves it together with the entity change (or right after the create's insert).
    private void WriteLog(string actionType, DdnsRecord record)
    {
        _db.ActivityLogs.Add(new ActivityLog
        {
            TargetType = "ddns_record",
            TargetId = record.Id,
            ActionType = actionType,
            Detail = JsonSerializer.Serialize(new
            {
                domain = record.Domain,
                dns_auth_config_id = record.DnsAuthConfigId,
                ip_source_id = record.IpSourceId,
                update_interval_seconds = record.UpdateIntervalSeconds,
                enabled = record.Enabled,
            }),
            Result = "Success",
            CreatedAt = DateTime.UtcNow,
        });
    }

    // The address family stored for an IP source, or null when the source is gone.
    private async Task<string?> FamilyOfAsync(int ipSourceId) =>
        await _db.PublicIpSources.Where(s => s.Id == ipSourceId).Select(s => s.AddressFamily).FirstOrDefaultAsync();

    // The record type is derived from the associated IP source's address family (ML02-008).
    private static dynamic MapToResponse(DdnsRecord e, string? sourceFamilyDb)
    {
        var recordType = sourceFamilyDb != null && DdnsEnumMap.TryFamilyFromDb(sourceFamilyDb, out var family)
            ? family == AddressFamily.Ipv4 ? "A" : "AAAA"
            : null;
        var resultOk = DdnsEnumMap.TryResultFromDb(e.LastResult, out var result);
        return new
        {
            e.Id,
            e.Domain,
            e.DnsAuthConfigId,
            e.IpSourceId,
            e.UpdateIntervalSeconds,
            e.Enabled,
            e.Description,
            record_type = recordType,
            e.CurrentIp,
            e.LastUpdatedAt,
            e.LastRunAt,
            last_result = resultOk ? result : (DdnsUpdateResult?)null,
            last_error_message = string.IsNullOrEmpty(e.LastErrorMessage) ? null : e.LastErrorMessage,
            e.CreatedAt,
            e.UpdatedAt,
        };
    }
}

public record CreateOrUpdateDdnsRecordRequest(
    string Domain,
    int DnsAuthConfigId,
    int IpSourceId,
    int? UpdateIntervalSeconds = null,
    bool? Enabled = null,
    string? Description = null
);

public record DdnsTriggerRequest(
    bool Overwrite = false
);
