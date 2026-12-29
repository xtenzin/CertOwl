using System.Linq;
using System.Threading.Tasks;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CertOwl.Controllers;

[ApiController]
[Route("v1/api/[controller]")]
public class DomainsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ILogger<DomainsController> _logger;
    private readonly CertificateService _certService;
    private readonly ISecretCipher _secretCipher;
    private readonly IPlatformRegistry _registry;

    public DomainsController(AppDbContext db, ILogger<DomainsController> logger, CertificateService certService, ISecretCipher secretCipher, IPlatformRegistry registry)
    {
        _db = db;
        _logger = logger;
        _certService = certService;
        _secretCipher = secretCipher;
        _registry = registry;
    }

    // POST /v1/api/Domains
    [HttpPost]
    public async Task<IActionResult> Create([FromBody] CreateOrUpdateDomainRequest dto)
    {
        if (string.IsNullOrWhiteSpace(dto.Name))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "name is required."), data = new { field = "name" } });
        if (string.IsNullOrWhiteSpace(dto.Type))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "type is required."), data = new { field = "type" } });
        if (dto.DnsAuthConfigId <= 0)
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "dns_auth_config_id is required."), data = new { field = "dns_auth_config_id" } });

        var dnsConfig = await _db.DnsAuthConfigs.FindAsync(dto.DnsAuthConfigId);
        if (dnsConfig == null)
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.DnsConfigNotFound, "dns auth config not found."), data = new { field = "dns_auth_config_id" } });

        // The issuer choice is mandatory from now on: an omitted value falls back to the first
        // registered issuer (rule 39); an unknown value is rejected instead of silently ignored.
        var issuer = string.IsNullOrWhiteSpace(dto.Issuer) ? _registry.Providers<IIssuer>().FirstOrDefault() : dto.Issuer.Trim();
        if (string.IsNullOrEmpty(issuer))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "issuer is required."), data = new { field = "issuer" } });
        if (!_registry.TryGet<IIssuer>(issuer, out _))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.ProviderUnsupported, $"Unsupported certificate issuer: '{issuer}'."), data = new { field = "issuer" } });

        var entity = new Domain
        {
            Name = dto.Name.Trim(),
            Type = dto.Type.Trim(),
            DnsAuthConfigId = dto.DnsAuthConfigId,
            ContactEmail = string.IsNullOrWhiteSpace(dto.ContactEmail) ? null : dto.ContactEmail.Trim(),
            Issuer = issuer,
            Status = "Pending",
            CreatedAt = DateTime.UtcNow,
            UpdatedAt = DateTime.UtcNow
        };
        _db.Domains.Add(entity);
        await _db.SaveChangesAsync();
        _logger.LogInformation("Created Domain id={Id} name={Name}", entity.Id, entity.Name);
        return CreatedAtAction(nameof(GetById), new { id = entity.Id }, new { code = "SUCCESS", message = "ok", data = MapToResponse(entity) });
    }

    // PUT /v1/api/Domains/{id}
    [HttpPut("{id}")]
    public async Task<IActionResult> Update(int id, [FromBody] CreateOrUpdateDomainRequest dto)
    {
        var entity = await _db.Domains.FindAsync(id);
        if (entity == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.DomainNotFound, "domain not found."), data = (object)null });

        if (string.IsNullOrWhiteSpace(dto.Name))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "name is required."), data = new { field = "name" } });
        if (string.IsNullOrWhiteSpace(dto.Type))
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "type is required."), data = new { field = "type" } });
        if (dto.DnsAuthConfigId <= 0)
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "dns_auth_config_id is required."), data = new { field = "dns_auth_config_id" } });

        var dnsConfig = await _db.DnsAuthConfigs.FindAsync(dto.DnsAuthConfigId);
        if (dnsConfig == null)
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.DnsConfigNotFound, "dns auth config not found."), data = new { field = "dns_auth_config_id" } });

        entity.Name = dto.Name.Trim();
        entity.Type = dto.Type.Trim();
        entity.DnsAuthConfigId = dto.DnsAuthConfigId;
        entity.ContactEmail = string.IsNullOrWhiteSpace(dto.ContactEmail) ? null : dto.ContactEmail.Trim();
        if (!string.IsNullOrWhiteSpace(dto.Issuer))
        {
            var issuer = dto.Issuer.Trim();
            if (!_registry.TryGet<IIssuer>(issuer, out _))
                return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.ProviderUnsupported, $"Unsupported certificate issuer: '{issuer}'."), data = new { field = "issuer" } });
            entity.Issuer = issuer;
        }
        entity.UpdatedAt = DateTime.UtcNow;
        await _db.SaveChangesAsync();
        _logger.LogInformation("Updated Domain id={Id}", id);
        return Ok(new { code = "SUCCESS", message = "ok", data = MapToResponse(entity) });
    }

    // GET /v1/api/Domains
    [HttpGet]
    public async Task<IActionResult> List([FromQuery] int? page = null, [FromQuery] int? page_size = null)
    {
        // pagination is opt-in: no parameters -> the full list (compatibility for existing callers)
        var (paginate, pageNo, pageSize) = Pagination.Normalize(page, page_size);
        var total = await _db.Domains.CountAsync();
        IQueryable<Domain> query = _db.Domains.OrderByDescending(x => x.Id);
        if (paginate)
            query = query.Skip((pageNo - 1) * pageSize).Take(pageSize);
        var items = await query.ToListAsync();
        return Ok(new { code = "SUCCESS", message = "ok", data = new { items = items.Select(MapToResponse), total, page = paginate ? (int?)pageNo : null, page_size = paginate ? (int?)pageSize : null } });
    }

    // GET /v1/api/Domains/{id}
    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(int id)
    {
        var entity = await _db.Domains.FindAsync(id);
        if (entity == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.DomainNotFound, "domain not found."), data = (object)null });
        return Ok(new { code = "SUCCESS", message = "ok", data = MapToResponse(entity) });
    }

    // DELETE /v1/api/Domains/{id}
    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(int id)
    {
        var entity = await _db.Domains.FindAsync(id);
        if (entity == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.DomainNotFound, "domain not found."), data = (object)null });
        _db.Domains.Remove(entity);
        await _db.SaveChangesAsync();
        _logger.LogInformation("Deleted Domain id={Id}", id);
        return Ok(new { code = "SUCCESS", message = "ok", data = (object)null });
    }

    // POST /v1/api/domains/{id}/issue
    [HttpPost("{id}/issue")]
    public async Task<IActionResult> Issue(int id)
    {
        var domain = await _db.Domains.FindAsync(id);
        if (domain == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.DomainNotFound, "domain not found."), data = (object)null });

        var result = await _certService.IssueCertificateAsync(id);
        if (result.Success)
            return Ok(new { code = "SUCCESS", message = "ok", data = new { domainId = id, result = "success", message = result.Message } });
        else
            return Ok(new { code = "FAILURE", message = result.Message, data = new { domainId = id, result = "failure", message = result.Message } });
    }

    // POST /v1/api/domains/{id}/test
    /// <summary>Tests DNS operation permissions for a domain: locate the zone, read records, add and remove a test TXT record, returning results step by step.</summary>
    [HttpPost("{id}/test")]
    public async Task<IActionResult> Test(int id, [FromServices] DnsCheckService checker)
    {
        // AsNoTracking keeps the entities detached so the decrypted secret is never written back.
        var domain = await _db.Domains.AsNoTracking().Include(d => d.DnsAuthConfig).FirstOrDefaultAsync(d => d.Id == id);
        if (domain == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.DomainNotFound, "domain not found."), data = (object)null });
        if (domain.DnsAuthConfig != null)
            domain.DnsAuthConfig.AccessKeySecret = _secretCipher.Decrypt(domain.DnsAuthConfig.AccessKeySecret);
        var report = await checker.CheckDomainAsync(domain, HttpContext.RequestAborted);
        return Ok(new { code = "SUCCESS", message = "ok", data = DnsCheckReportResponse.From(report) });
    }

    private static dynamic MapToResponse(Domain e)
    {
        return new { e.Id, e.Name, e.Type, e.DnsAuthConfigId, e.ContactEmail, e.Issuer, e.Status, e.CreatedAt, e.UpdatedAt };
    }
}

public record CreateOrUpdateDomainRequest(
    string Name,
    string Type,
    int DnsAuthConfigId,
    string? ContactEmail = null,
    string? Issuer = null
);
