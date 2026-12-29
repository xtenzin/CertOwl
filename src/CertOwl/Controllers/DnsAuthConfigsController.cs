using System.Linq;
using System.Threading.Tasks;
using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CertOwl.Controllers;

[ApiController]
[Route("v1/api/dns-auth-configs")]
public class DnsAuthConfigsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ILogger<DnsAuthConfigsController> _logger;
    private readonly ISecretCipher _secretCipher;

    public DnsAuthConfigsController(AppDbContext db, ILogger<DnsAuthConfigsController> logger, ISecretCipher secretCipher)
    {
        _db = db;
        _logger = logger;
        _secretCipher = secretCipher;
    }

    // POST /v1/api/dns-auth-configs
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateOrUpdateDnsAuthConfigRequest dto)
    {
        if (string.IsNullOrWhiteSpace(dto.ProviderType))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "provider_type is required."), data = new { field = "provider_type" } });
        if (string.IsNullOrWhiteSpace(dto.AccessKeyId))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "access_key_id is required."), data = new { field = "access_key_id" } });
        if (string.IsNullOrWhiteSpace(dto.AccessKeySecret))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "access_key_secret is required."), data = new { field = "access_key_secret" } });
        if (dto.ProviderType.Trim().Equals("huaweicloud", System.StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(dto.Region))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.RegionRequiredHuawei, "region is required for huaweicloud."), data = new { field = "region" } });
        if (string.IsNullOrWhiteSpace(dto.Name))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "name is required."), data = new { field = "name" } });

        var entity = new DnsAuthConfig
        {
            ProviderType = dto.ProviderType.Trim(),
            AccessKeyId = dto.AccessKeyId.Trim(),
            // The secret is stored encrypted (self-contained AES-256-GCM, see SecretCipher); the
            // Access Key ID is not secret and stays in the clear.
            AccessKeySecret = _secretCipher.Encrypt(dto.AccessKeySecret),
            Name = dto.Name.Trim(),
            Region = (dto.Region ?? string.Empty).Trim(),
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _db.DnsAuthConfigs.Add(entity);
        await _db.SaveChangesAsync();
        _logger.LogInformation("Created DnsAuthConfig id={Id}", entity.Id);
        return CreatedAtAction(nameof(GetById), new { id = entity.Id }, new { code = "SUCCESS", message = "ok", data = MapToResponse(entity) });
    }

    // PUT /v1/api/dns-auth-configs/{id}
    [HttpPut("{id}")]
    public async Task<IActionResult> Update(int id, [FromBody] CreateOrUpdateDnsAuthConfigRequest dto)
    {
        var entity = await _db.DnsAuthConfigs.FindAsync(id);
        if (entity == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.ConfigNotFound, "dns auth config not found."), data = (object)null });

        if (string.IsNullOrWhiteSpace(dto.ProviderType))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "provider_type is required."), data = new { field = "provider_type" } });
        if (dto.ProviderType.Trim().Equals("huaweicloud", System.StringComparison.OrdinalIgnoreCase) && string.IsNullOrWhiteSpace(dto.Region))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.RegionRequiredHuawei, "region is required for huaweicloud."), data = new { field = "region" } });
        if (string.IsNullOrWhiteSpace(dto.Name))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "name is required."), data = new { field = "name" } });

        entity.ProviderType = dto.ProviderType.Trim();
        entity.AccessKeyId = dto.AccessKeyId.Trim();
        if (!string.IsNullOrWhiteSpace(dto.AccessKeySecret) && !dto.AccessKeySecret.Contains("****"))
            entity.AccessKeySecret = _secretCipher.Encrypt(dto.AccessKeySecret);
        entity.Name = dto.Name.Trim();
        entity.Region = (dto.Region ?? string.Empty).Trim();
        entity.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        _logger.LogInformation("Updated DnsAuthConfig id={Id}", id);
        return Ok(new { code = "SUCCESS", message = "ok", data = MapToResponse(entity) });
    }

    // GET /v1/api/dns-auth-configs
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int? page = null, [FromQuery] int? page_size = null)
    {
        // pagination is opt-in: no parameters -> the full list (compatibility for existing callers)
        var (paginate, pageNo, pageSize) = Pagination.Normalize(page, page_size);
        var total = await _db.DnsAuthConfigs.CountAsync();
        IQueryable<DnsAuthConfig> query = _db.DnsAuthConfigs.OrderByDescending(x => x.Id);
        if (paginate)
            query = query.Skip((pageNo - 1) * pageSize).Take(pageSize);
        var items = await query.ToListAsync();
        return Ok(new { code = "SUCCESS", message = "ok", data = new { items = items.Select(MapToResponse), total, page = paginate ? (int?)pageNo : null, page_size = paginate ? (int?)pageSize : null } });
    }

    // GET /v1/api/dns-auth-configs/{id}
    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(int id)
    {
        var entity = await _db.DnsAuthConfigs.FindAsync(id);
        if (entity == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.ConfigNotFound, "dns auth config not found."), data = (object)null });
        return Ok(new { code = "SUCCESS", message = "ok", data = MapToResponse(entity) });
    }

    // DELETE /v1/api/dns-auth-configs/{id}
    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(int id)
    {
        var entity = await _db.DnsAuthConfigs.FindAsync(id);
        if (entity == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.ConfigNotFound, "dns auth config not found."), data = (object)null });

        // HI01-005 revision: a config still referenced by domains or DDNS records must not be
        // deleted; answer with the business code instead of letting the foreign key explode.
        if (await _db.Domains.AnyAsync(d => d.DnsAuthConfigId == id) || await _db.DdnsRecords.AnyAsync(r => r.DnsAuthConfigId == id))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.DnsConfigInUse, "the dns auth config is still referenced by domains or ddns records; handle those records first."), data = (object)null });

        _db.DnsAuthConfigs.Remove(entity);
        await _db.SaveChangesAsync();
        _logger.LogInformation("Deleted DnsAuthConfig id={Id}", id);
        return Ok(new { code = "SUCCESS", message = "ok", data = (object)null });
    }

    // POST /v1/api/dns-auth-configs/{id}/test
    /// <summary>Tests the AK identity of the DNS credential config, returning the provider's call results step by step.</summary>
    [HttpPost("{id}/test")]
    public async Task<IActionResult> Test(int id, [FromServices] DnsCheckService checker)
    {
        // AsNoTracking keeps the entity detached so the decrypted secret is never written back.
        var config = await _db.DnsAuthConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == id);
        if (config == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.ConfigNotFound, "dns auth config not found."), data = (object)null });
        config.AccessKeySecret = _secretCipher.Decrypt(config.AccessKeySecret);
        var report = await checker.CheckCredentialAsync(config, HttpContext.RequestAborted);
        return Ok(new { code = "SUCCESS", message = "ok", data = DnsCheckReportResponse.From(report) });
    }

    private dynamic MapToResponse(DnsAuthConfig e)
    {
        return new
        {
            e.Id,
            e.ProviderType,
            e.Name,
            e.AccessKeyId,
            AccessKeySecret = CertOwl.Services.DataMask.MaskSecret(_secretCipher.Decrypt(e.AccessKeySecret)),
            e.Region,
            e.CreatedAt,
            e.UpdatedAt
        };
    }
}

public record CreateOrUpdateDnsAuthConfigRequest(
    string ProviderType,
    string AccessKeyId,
    string AccessKeySecret,
    string? Name = null,
    string? Region = null
);
