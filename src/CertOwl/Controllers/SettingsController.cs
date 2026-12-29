using CertOwl.Services;
using Microsoft.AspNetCore.Mvc;

namespace CertOwl.Controllers;

/// <summary>
/// System settings (HI07): the activity log retention and the cert-expiring notification tiers.
/// PUT is a whole replacement — both fields are required (ML01-010); values are validated here
/// and stored in the app_settings store, so every change takes effect immediately (rule 40).
/// </summary>
[ApiController]
[Route("v1/api/settings")]
public class SettingsController : ControllerBase
{
    private readonly AppSettingService _settings;

    public SettingsController(AppSettingService settings)
    {
        _settings = settings;
    }

    // GET /v1/api/settings
    [HttpGet]
    public async Task<IActionResult> Get(CancellationToken ct)
    {
        var retention = await _settings.GetRetentionDaysAsync(ct);
        var thresholds = await _settings.GetThresholdsAsync(ct);
        return Ok(new { code = "SUCCESS", message = "ok", data = new { log_retention_days = retention, cert_expiring_thresholds = thresholds } });
    }

    // PUT /v1/api/settings
    [HttpPut]
    public async Task<IActionResult> Update([FromBody] UpdateSettingsRequest dto, CancellationToken ct)
    {
        if (dto.LogRetentionDays is null)
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "log_retention_days is required."), data = new { field = "log_retention_days" } });
        if (dto.LogRetentionDays.Value < 0)
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.LogRetentionInvalid, "log retention days must not be negative; 0 means unlimited."), data = new { field = "log_retention_days" } });
        if (dto.CertExpiringThresholds is null)
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.FieldRequired, "cert_expiring_thresholds is required."), data = new { field = "cert_expiring_thresholds" } });

        // CI15-005: exactly three strictly descending positive integers.
        var thresholds = dto.CertExpiringThresholds;
        if (thresholds.Count != 3 || thresholds[0] <= thresholds[1] || thresholds[1] <= thresholds[2] || thresholds[2] <= 0)
            return BadRequest(new { code = 400, message = Rcodes.Msg(Rcodes.CertExpiringThresholdsInvalid, "cert expiring thresholds must be three descending positive integers."), data = new { field = "cert_expiring_thresholds" } });

        await _settings.SetRetentionDaysAsync(dto.LogRetentionDays.Value, ct);
        await _settings.SetThresholdsAsync(thresholds.ToArray(), ct);
        return Ok(new { code = "SUCCESS", message = "ok", data = new { log_retention_days = dto.LogRetentionDays.Value, cert_expiring_thresholds = thresholds } });
    }
}

public record UpdateSettingsRequest(int? LogRetentionDays, List<int>? CertExpiringThresholds);
