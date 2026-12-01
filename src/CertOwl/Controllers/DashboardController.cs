using System.Threading.Tasks;
using CertOwl.Data;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CertOwl.Controllers;

/// <summary>Dashboard statistics.</summary>
[ApiController]
[Route("v1/api/[controller]")]
public class DashboardController : ControllerBase
{
    private readonly AppDbContext _db;

    public DashboardController(AppDbContext db) => _db = db;

    // GET /v1/api/Dashboard
    [HttpGet]
    public async Task<IActionResult> Get()
    {
        var data = new
        {
            TotalDomains = await _db.Domains.CountAsync(),
            IssuedCerts = await _db.Certificates.CountAsync(c => c.Status == "Issued"),
            PendingCerts = await _db.Certificates.CountAsync(c => c.Status == "RenewFailed" || c.Status == "Expired"),
            TotalLogs = await _db.ActivityLogs.CountAsync()
        };
        return Ok(new { code = "SUCCESS", message = "ok", data });
    }
}
