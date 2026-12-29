using System.Linq;
using System.Threading.Tasks;
using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Services;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;

namespace CertOwl.Controllers;

[ApiController]
[Route("v1/api/activity-logs")]
public class ActivityLogsController : ControllerBase
{
    private readonly AppDbContext _db;
    private readonly ActivityLogCleanupService _cleanup;
    private readonly ILogger<ActivityLogsController> _logger;

    public ActivityLogsController(AppDbContext db, ActivityLogCleanupService cleanup, ILogger<ActivityLogsController> logger)
    {
        _db = db;
        _cleanup = cleanup;
        _logger = logger;
    }

    // GET /v1/api/activity-logs
    [HttpGet]
    public async Task<IActionResult> List(
        [FromQuery] int? page = null,
        [FromQuery] int? page_size = null,
        [FromQuery] string? target_type = null,
        [FromQuery] int? target_id = null,
        [FromQuery] string? action_type = null,
        [FromQuery] string? result = null)
    {
        // pagination is opt-in: no parameters -> the full list (compatibility for existing callers)
        var (paginate, pageNo, pageSize) = Pagination.Normalize(page, page_size);

        var query = _db.ActivityLogs.AsQueryable();
        if (!string.IsNullOrEmpty(target_type))
            query = query.Where(l => l.TargetType == target_type);
        if (target_id.HasValue)
            query = query.Where(l => l.TargetId == target_id.Value);
        if (!string.IsNullOrEmpty(action_type))
            query = query.Where(l => l.ActionType.Contains(action_type));
        if (!string.IsNullOrEmpty(result))
            query = query.Where(l => l.Result == result);
        query = query.OrderByDescending(l => l.CreatedAt);

        var total = await query.CountAsync();
        if (paginate)
            query = query.Skip((pageNo - 1) * pageSize).Take(pageSize);
        var items = await query.ToListAsync();

        return Ok(new { code = "SUCCESS", message = "ok", data = new { items = items.Select(MapToResponse), total, page = paginate ? (int?)pageNo : null, page_size = paginate ? (int?)pageSize : null } });
    }

    // GET /v1/api/activity-logs/{id}
    [HttpGet("{id}")]
    public async Task<IActionResult> GetById(int id)
    {
        var entity = await _db.ActivityLogs.FindAsync(id);
        if (entity == null)
            return NotFound(new { code = 404, message = Rcodes.Msg(Rcodes.LogNotFound, "activity log not found."), data = (object)null });
        return Ok(new { code = "SUCCESS", message = "ok", data = MapToResponse(entity) });
    }

    // POST /v1/api/activity-logs/cleanup (HI04-003): one pass of the retention policy on demand.
    // A retention of 0 deletes nothing and reports 0 (rule 42, CI15-003).
    [HttpPost("cleanup")]
    public async Task<IActionResult> Cleanup(CancellationToken ct)
    {
        var deleted = await _cleanup.CleanupAsync(ct);
        _logger.LogInformation("Manual activity log cleanup deleted {Count} item(s).", deleted);
        return Ok(new { code = "SUCCESS", message = "ok", data = new { deleted_count = deleted } });
    }

    private static dynamic MapToResponse(ActivityLog e)
    {
        return new
        {
            e.Id,
            e.TargetType,
            e.TargetId,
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
