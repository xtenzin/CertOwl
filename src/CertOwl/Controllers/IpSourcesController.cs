using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CertOwl.Controllers;

/// <summary>
/// Public IP source management (HI05): CRUD plus an on-the-spot test that fetches and parses
/// once. The test carries the configuration in its request body, so it works for configurations
/// that are not saved yet (HI05-006, rule 29).
/// </summary>
[ApiController]
[Route("v1/api/ip-sources")]
public class IpSourcesController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly IpSourceService _ipSourceService;
    private readonly IIpSourceSnapshotStore _snapshotStore;
    private readonly ILogger<IpSourcesController> _logger;

    public IpSourcesController(AppDbContext db, IpSourceService ipSourceService, IIpSourceSnapshotStore snapshotStore, ILogger<IpSourcesController> logger)
    {
        _db = db;
        _ipSourceService = ipSourceService;
        _snapshotStore = snapshotStore;
        _logger = logger;
    }

    // POST /v1/api/ip-sources
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateOrUpdateIpSourceRequest dto)
    {
        var invalid = ValidateRequest(dto);
        if (invalid != null)
            return invalid;

        var entity = new PublicIpSource
        {
            Name = dto.Name.Trim(),
            Provider = dto.Provider.Trim(),
            ParseRule = DdnsEnumMap.ParseRuleToDb(dto.ParseRule!.Value),
            Url = dto.Url.Trim(),
            AddressFamily = DdnsEnumMap.FamilyToDb(dto.AddressFamily!.Value),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow,
        };
        _db.PublicIpSources.Add(entity);
        await _db.SaveChangesAsync();
        _logger.LogInformation("Created PublicIpSource id={Id}", entity.Id);
        return CreatedAtAction(nameof(GetById), new { id = entity.Id }, new { code = "SUCCESS", message = "ok", data = MapToResponse(entity) });
    }

    // PUT /v1/api/ip-sources/{id}
    [HttpPut("{id}")]
    public async Task<IActionResult> Update(int id, [FromBody] CreateOrUpdateIpSourceRequest dto)
    {
        var entity = await _db.PublicIpSources.FindAsync(id);
        if (entity == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.IpSourceNotFound, "public ip source not found."), data = (object)null });

        var invalid = ValidateRequest(dto);
        if (invalid != null)
            return invalid;

        entity.Name = dto.Name.Trim();
        entity.Provider = dto.Provider.Trim();
        entity.ParseRule = DdnsEnumMap.ParseRuleToDb(dto.ParseRule!.Value);
        entity.Url = dto.Url.Trim();
        entity.AddressFamily = DdnsEnumMap.FamilyToDb(dto.AddressFamily!.Value);
        entity.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        _logger.LogInformation("Updated PublicIpSource id={Id}", id);
        return Ok(new { code = "SUCCESS", message = "ok", data = MapToResponse(entity) });
    }

    // GET /v1/api/ip-sources
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int? page = null, [FromQuery] int? page_size = null)
    {
        // pagination is opt-in: no parameters -> the full list (HI05-003)
        var (paginate, pageNo, pageSize) = Pagination.Normalize(page, page_size);
        var total = await _db.PublicIpSources.CountAsync();
        IQueryable<PublicIpSource> query = _db.PublicIpSources.OrderByDescending(x => x.Id);
        if (paginate)
            query = query.Skip((pageNo - 1) * pageSize).Take(pageSize);
        var items = await query.ToListAsync();
        return Ok(new { code = "SUCCESS", message = "ok", data = new { items = items.Select(MapToResponse), total, page = paginate ? (int?)pageNo : null, page_size = paginate ? (int?)pageSize : null } });
    }

    // GET /v1/api/ip-sources/{id}
    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(int id)
    {
        var entity = await _db.PublicIpSources.FindAsync(id);
        if (entity == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.IpSourceNotFound, "public ip source not found."), data = (object)null });
        return Ok(new { code = "SUCCESS", message = "ok", data = MapToResponse(entity) });
    }

    // DELETE /v1/api/ip-sources/{id}
    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(int id)
    {
        var entity = await _db.PublicIpSources.FindAsync(id);
        if (entity == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.IpSourceNotFound, "public ip source not found."), data = (object)null });

        // Rule 28: a source still referenced by DDNS records must not be deleted.
        if (await _db.DdnsRecords.AnyAsync(r => r.IpSourceId == id))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.IpSourceInUse, "the ip source is still referenced by ddns records; handle those records first."), data = (object)null });

        _db.PublicIpSources.Remove(entity);
        await _db.SaveChangesAsync();
        _logger.LogInformation("Deleted PublicIpSource id={Id}", id);
        return Ok(new { code = "SUCCESS", message = "ok", data = (object)null });
    }

    // POST /v1/api/ip-sources/test
    /// <summary>Tests a configuration on the spot: one fetch-and-parse run, no record update (rule 29).</summary>
    [HttpPost("test")]
    public async Task<IActionResult> Test([FromBody] IpSourceTestRequest dto)
    {
        if (!IpProviders.IsSupported(dto.Provider))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.ProviderUnsupported, $"Unsupported ip source provider: '{dto.Provider?.Trim()}'.") });
        if (dto.ParseRule is null || !Enum.IsDefined(typeof(IpParseRule), dto.ParseRule.Value))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "parse_rule is required."), data = new { field = "parse_rule" } });
        if (string.IsNullOrWhiteSpace(dto.Url))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "url is required."), data = new { field = "url" } });

        var outcome = await _ipSourceService.TestAsync(dto.Provider.Trim(), dto.ParseRule.Value, dto.Url.Trim(), HttpContext.RequestAborted);
        // Rule 38: a test of a saved source refreshes its snapshot; a test of an unsaved
        // configuration carries no id and refreshes nothing.
        if (dto.Id is int sourceId)
            await _snapshotStore.RecordAsync(sourceId, outcome, HttpContext.RequestAborted);
        return Ok(new
        {
            code = "SUCCESS",
            message = "ok",
            data = new
            {
                raw_response = outcome.RawResponse,
                ip = outcome.Ip,
                address_family = outcome.AddressFamily,
                error_message = outcome.ErrorMessage,
            },
        });
    }

    // Shared validation of the create/update request; null when the request is valid. The enum
    // fields are nullable so an omitted field is caught here instead of binding to the first member.
    private IActionResult? ValidateRequest(CreateOrUpdateIpSourceRequest dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Name))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "name is required."), data = new { field = "name" } });
        if (!IpProviders.IsSupported(dto.Provider))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.ProviderUnsupported, $"Unsupported ip source provider: '{dto.Provider?.Trim()}'.") });
        if (dto.ParseRule is null || !Enum.IsDefined(typeof(IpParseRule), dto.ParseRule.Value))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "parse_rule is required."), data = new { field = "parse_rule" } });
        if (string.IsNullOrWhiteSpace(dto.Url))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "url is required."), data = new { field = "url" } });
        if (dto.AddressFamily is null || !Enum.IsDefined(typeof(AddressFamily), dto.AddressFamily.Value))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "address_family is required."), data = new { field = "address_family" } });
        return null;
    }

    private static dynamic MapToResponse(PublicIpSource e)
    {
        return new
        {
            e.Id,
            e.Name,
            e.Provider,
            parse_rule = DdnsEnumMap.TryParseRuleFromDb(e.ParseRule, out var rule) ? rule : (IpParseRule?)null,
            e.Url,
            address_family = DdnsEnumMap.TryFamilyFromDb(e.AddressFamily, out var family) ? family : (AddressFamily?)null,
            e.CreatedAt,
            e.UpdatedAt,
            e.LastFetchedAt,
            e.LastIp,
            e.LastErrorMessage,
        };
    }
}

public record CreateOrUpdateIpSourceRequest(
    string Name,
    string Provider,
    IpParseRule? ParseRule,
    string Url,
    AddressFamily? AddressFamily
);

public record IpSourceTestRequest(
    string Provider,
    IpParseRule? ParseRule,
    string Url,
    int? Id = null
);
