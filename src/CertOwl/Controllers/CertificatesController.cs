using System.Linq;
using System.Threading.Tasks;
using CertOwl.Data;
using CertOwl.Models;
using CertOwl.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CertOwl.Controllers;

[ApiController]
[Route("v1/api/[controller]")]
public class CertificatesController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ILogger<CertificatesController> _logger;
    private readonly CertificateService _certService;
    private readonly CertificateSyncService _syncService;
    private readonly CertificateCdnService _cdnService;

    public CertificatesController(AppDbContext db, ILogger<CertificatesController> logger, CertificateService certService, CertificateSyncService syncService, CertificateCdnService cdnService)
    {
        _db = db;
        _logger = logger;
        _certService = certService;
        _syncService = syncService;
        _cdnService = cdnService;
    }

    // GET /v1/api/Certificates
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] int? page = null,
        [FromQuery] int? page_size = null,
        [FromQuery] int? domain_id = null)
    {
        // pagination is opt-in: no parameters -> the full list (compatibility for existing callers)
        var (paginate, pageNo, pageSize) = Pagination.Normalize(page, page_size);

        var query = _db.Certificates.AsQueryable();
        if (domain_id.HasValue)
            query = query.Where(c => c.DomainId == domain_id.Value);
        query = query.OrderByDescending(x => x.Id);

        var total = await query.CountAsync();
        if (paginate)
            query = query.Skip((pageNo - 1) * pageSize).Take(pageSize);
        var items = await query.ToListAsync();

        return Ok(new { code = "SUCCESS", message = "ok", data = new { items = items.Select(MapToResponse), total, page = paginate ? (int?)pageNo : null, page_size = paginate ? (int?)pageSize : null } });
    }

    // GET /v1/api/Certificates/{id}
    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(int id)
    {
        var entity = await _db.Certificates.FindAsync(id);
        if (entity == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.CertNotFound, "certificate not found."), data = (object)null });
        return Ok(new { code = "SUCCESS", message = "ok", data = MapToResponse(entity) });
    }

    // DELETE /v1/api/Certificates/{id}
    [HttpDelete("{id}")]
    public async Task<IActionResult> Delete(int id)
    {
        var entity = await _db.Certificates.FindAsync(id);
        if (entity == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.CertNotFound, "certificate not found."), data = (object)null });
        _db.Certificates.Remove(entity);
        await _db.SaveChangesAsync();
        _logger.LogInformation("Deleted Certificate id={Id}", id);
        return Ok(new { code = "SUCCESS", message = "ok", data = (object)null });
    }

    // POST /v1/api/Certificates/{id}/renew
    [HttpPost("{id}/renew")]
    public async Task<IActionResult> Renew(int id)
    {
        var cert = await _db.Certificates.FindAsync(id);
        if (cert == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.CertNotFound, "certificate not found."), data = (object)null });

        var result = await _certService.RenewCertificateAsync(id);
        if (result.Success)
            return Ok(new { code = "SUCCESS", message = "ok", data = new { certificateId = id, result = "success", message = result.Message } });
        else
            return Ok(new { code = "FAILURE", message = result.Message, data = new { certificateId = id, result = "failure", message = result.Message } });
    }

    // POST /v1/api/Certificates/{id}/sync
    /// <summary>Syncs the certificate to the domain provider's certificate hosting; returns a step report (codes + args).</summary>
    [HttpPost("{id}/sync")]
    public async Task<IActionResult> Sync(int id)
    {
        var cert = await _db.Certificates.FindAsync(id);
        if (cert == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.CertNotFound, "certificate not found."), data = (object)null });
        var domain = await _db.Domains.Include(d => d.DnsAuthConfig).FirstOrDefaultAsync(d => d.Id == cert.DomainId);
        if (domain == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.DomainNotFound, "domain not found."), data = (object)null });

        var report = await _syncService.SyncToHostingAsync(cert, domain);
        _logger.LogInformation("Certificate id={Id} hosting sync finished, success={Success}", id, report.Success);
        return Ok(new { code = "SUCCESS", message = "ok", data = DnsCheckReportResponse.From(report) });
    }

    // POST /v1/api/Certificates/{id}/cdn-update
    /// <summary>Ensures hosting, then binds the certificate to matched CDN accelerated domains; returns a step report.</summary>
    [HttpPost("{id}/cdn-update")]
    public async Task<IActionResult> CdnUpdate(int id)
    {
        var cert = await _db.Certificates.FindAsync(id);
        if (cert == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.CertNotFound, "certificate not found."), data = (object)null });
        var domain = await _db.Domains.Include(d => d.DnsAuthConfig).FirstOrDefaultAsync(d => d.Id == cert.DomainId);
        if (domain == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.DomainNotFound, "domain not found."), data = (object)null });

        var report = await _cdnService.UpdateCdnAsync(cert, domain);
        _logger.LogInformation("Certificate id={Id} CDN update finished, success={Success}", id, report.Success);
        return Ok(new { code = "SUCCESS", message = "ok", data = DnsCheckReportResponse.From(report) });
    }

    // GET /v1/api/Certificates/{id}/download
    /// <summary>Downloads the ZIP: fullchain.pem, key.pem, ssl.conf.</summary>
    [HttpGet("{id}/download")]
    public async Task<IActionResult> Download(int id)
    {
        var cert = await _db.Certificates.FindAsync(id);
        if (cert == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.CertNotFound, "certificate not found."), data = (object)null });
        return File(CertificatePackage.BuildZip(cert), "application/zip", CertificatePackage.FileName(cert));
    }

    private static dynamic MapToResponse(Certificate e)
    {
        return new
        {
            e.Id,
            e.DomainId,
            e.DomainName,
            e.Type,
            e.Issuer,
            e.CertPath,
            e.FullchainPem,
            e.KeyPem,
            e.IssuedAt,
            e.ExpiresAt,
            e.Status,
            e.RenewalCount,
            e.CreatedAt,
            e.UpdatedAt
        };
    }
}
