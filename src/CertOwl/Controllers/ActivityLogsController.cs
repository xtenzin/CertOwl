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
public class ActivityLogsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ILogger<ActivityLogsController> _logger;

    public ActivityLogsController(AppDbContext db, ILogger<ActivityLogsController> logger)
    {
        _db = db;
        _logger = logger;
    }

    // GET /v1/api/ActivityLogs
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] int page = 1,
        [FromQuery] int page_size = 20,
        [FromQuery] int? domain_id = null,
        [FromQuery] string? action_type = null,
        [FromQuery] string? result = null)
    {
        if (page < 1) page = 1;
        if (page_size < 1 || page_size > 100) page_size = 20;
        var skip = (page - 1) * page_size;

        var query = _db.ActivityLogs.AsQueryable();
        if (domain_id.HasValue)
            query = query.Where(l => l.DomainId == domain_id.Value);
        if (!string.IsNullOrEmpty(action_type))
            query = query.Where(l => l.ActionType.Contains(action_type));
        if (!string.IsNullOrEmpty(result))
            query = query.Where(l => l.Result == result);

        var total = await query.CountAsync();
        var items = await query
            .OrderByDescending(l => l.CreatedAt)
            .Skip(skip)
            .Take(page_size)
            .ToListAsync();

        return Ok(new { code = "SUCCESS", message = "ok", data = new { items = items.Select(MapToResponse), total, page, page_size } });
    }

    // GET /v1/api/ActivityLogs/{id}
    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(int id)
    {
        var entity = await _db.ActivityLogs.FindAsync(id);
        if (entity == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.LogNotFound, "activity log not found."), data = (object)null });
        return Ok(new { code = "SUCCESS", message = "ok", data = MapToResponse(entity) });
    }

    private static dynamic MapToResponse(ActivityLog e)
    {
        return new
        {
            e.Id,
            e.DomainId,
            e.ActionType,
            e.Detail,
            e.Result,
            e.ErrorMessage,
            e.IpAddress,
            e.ApiKeyMask,
            e.CreatedAt
        };
    }
}
