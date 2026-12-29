using System.Linq;
using System.Threading.Tasks;
using CertOwl.Core.Models;
using CertOwl.Data;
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
    private readonly ISecretCipher _secretCipher;

    public CertificatesController(AppDbContext db, ILogger<CertificatesController> logger, CertificateService certService, CertificateSyncService syncService, CertificateCdnService cdnService, ISecretCipher secretCipher)
    {
        _db = db;
        _logger = logger;
        _certService = certService;
        _syncService = syncService;
        _cdnService = cdnService;
        _secretCipher = secretCipher;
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
    /// <summary>Syncs the certificate to the cloud hosting of the selected DNS credential configs
    /// (default: the domain's bound one); with several configs each is synced in turn and the
    /// per-config step reports are returned as a list.</summary>
    [HttpPost("{id}/sync")]
    public async Task<IActionResult> Sync(int id, [FromBody] SyncCertificateTargetsRequest? req)
    {
        var (cert, domain, configs, err) = await LoadSyncTargetsAsync(id, req);
        if (err != null)
            return err;

        var reports = new List<DnsCheckReport>();
        foreach (var config in configs)
            reports.Add(await _syncService.SyncToHostingAsync(cert, domain, config));
        foreach (var report in reports)
            _logger.LogInformation("Certificate id={Id} hosting sync ({ConfigName}) finished, success={Success}", id, report.Args?["config_name"], report.Success);
        return Ok(new { code = "SUCCESS", message = "ok", data = DnsCheckReportResponse.FromMany(reports) });
    }

    // POST /v1/api/Certificates/{id}/cdn-update
    /// <summary>Ensures hosting, then binds the certificate to matched CDN accelerated domains of
    /// the selected DNS credential configs (default: the domain's bound one); with several configs
    /// each is processed in turn and the per-config step reports are returned as a list.</summary>
    [HttpPost("{id}/cdn-update")]
    public async Task<IActionResult> CdnUpdate(int id, [FromBody] SyncCertificateTargetsRequest? req)
    {
        var (cert, domain, configs, err) = await LoadSyncTargetsAsync(id, req);
        if (err != null)
            return err;

        var reports = new List<DnsCheckReport>();
        foreach (var config in configs)
            reports.Add(await _cdnService.UpdateCdnAsync(cert, domain, config));
        foreach (var report in reports)
            _logger.LogInformation("Certificate id={Id} CDN update ({ConfigName}) finished, success={Success}", id, report.Args?["config_name"], report.Success);
        return Ok(new { code = "SUCCESS", message = "ok", data = DnsCheckReportResponse.FromMany(reports) });
    }

    // Resolves the certificate, its domain and the credential configs to sync against. The request
    // body is optional: no body (or an empty config list) keeps the historical single-target
    // behavior — the domain's bound DNS credential config. Unknown ids in the list are rejected.
    private async Task<(Certificate Cert, Domain Domain, List<DnsAuthConfig> Configs, IActionResult? Error)> LoadSyncTargetsAsync(int id, SyncCertificateTargetsRequest? req)
    {
        var cert = await _db.Certificates.FindAsync(id);
        if (cert == null)
            return (null!, null!, new List<DnsAuthConfig>(), NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.CertNotFound, "certificate not found."), data = (object)null }));
        var domain = await _db.Domains.Include(d => d.DnsAuthConfig).FirstOrDefaultAsync(d => d.Id == cert.DomainId);
        if (domain == null)
            return (null!, null!, new List<DnsAuthConfig>(), NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.DomainNotFound, "domain not found."), data = (object)null }));

        var ids = req?.DnsConfigIds is { Count: > 0 } ? req.DnsConfigIds.Distinct().ToList() : new List<int> { domain.DnsAuthConfigId };
        var configs = new List<DnsAuthConfig>();
        foreach (var cid in ids)
        {
            // AsNoTracking keeps the entity detached so the decrypted secret can never be written
            // back to the database; the cloud calls below need the plaintext.
            var config = await _db.DnsAuthConfigs.AsNoTracking().FirstOrDefaultAsync(c => c.Id == cid);
            if (config == null)
                return (null!, null!, new List<DnsAuthConfig>(), BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.DnsConfigNotFound, $"dns auth config {cid} not found."), data = (object)new { field = "dns_config_ids" } }));
            config.AccessKeySecret = _secretCipher.Decrypt(config.AccessKeySecret);
            configs.Add(config);
        }
        return (cert, domain, configs, null);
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

/// <summary>Optional request body of the sync and CDN-update endpoints: the DNS credential
/// configs to act against. Omitted or empty means the domain's bound config (the historical
/// behavior); several ids sync/deliver the certificate to several clouds in one call.</summary>
/// <param name="DnsConfigIds">DnsAuthConfig ids; the domain's bound config is the default.</param>
public record SyncCertificateTargetsRequest(List<int>? DnsConfigIds = null);
