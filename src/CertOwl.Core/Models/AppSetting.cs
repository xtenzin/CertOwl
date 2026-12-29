using System;

namespace CertOwl.Core.Models;

/// <summary>Global setting in key-value form (P2-03 TB01-008); the concrete keys are
/// program-managed constants (SettingKeys) and the value is always text.</summary>
public class AppSetting
{
    /// <summary>Setting key; string primary key, not auto-increment.</summary>
    public string Key { get; set; } = string.Empty;

    /// <summary>Setting value.</summary>
    public string Value { get; set; } = string.Empty;

    /// <summary>Update time (UTC).</summary>
    public DateTime UpdatedAt { get; set; } = DateTime.UtcNow;
}
