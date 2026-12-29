namespace CertOwl.Core.Models;

/// <summary>Outcome of one DNS check step.</summary>
public enum DnsCheckStatus
{
    /// <summary>Passed.</summary>
    Passed,

    /// <summary>Failed.</summary>
    Failed,

    /// <summary>Not executed because an earlier step failed.</summary>
    Skipped,
}

/// <summary>
/// One step of a DNS check. The backend emits only a business code plus machine-readable
/// arguments; every human-readable wording lives in the UI (message table in
/// wwwroot/js/api.js), keyed by code and status. Codes are a public contract — the API
/// returns them verbatim, so renaming one is a breaking change.
/// </summary>
/// <param name="Code">Business code of the check item, e.g. <c>STEP.REGION</c>. Same codes across all providers.</param>
/// <param name="Status">Outcome.</param>
/// <param name="Args">Values for the UI templates: ids, names, and raw error fragments from the provider. Never wording authored by CertOwl. A failed step caused by a provider error carries the error kind as <c>error_code</c> plus that error's own args.</param>
public sealed record DnsCheckStep(string Code, DnsCheckStatus Status, IReadOnlyDictionary<string, string>? Args = null);

/// <summary>
/// The full result of one DNS check run. Each provider implementation builds its steps in
/// its own call order; upper layers only add the report code/args and render.
/// </summary>
/// <param name="Code">Report code, e.g. <c>CHECK.CREDENTIAL</c>; the UI derives title and notes from it.</param>
/// <param name="Steps">Steps in execution order.</param>
/// <param name="Args">Values for the report title templates (config name, domain).</param>
public sealed record DnsCheckReport(string Code, IReadOnlyList<DnsCheckStep> Steps, IReadOnlyDictionary<string, string>? Args = null)
{
    /// <summary>True when there is at least one step and all of them passed.</summary>
    public bool Success => Steps.Count > 0 && Steps.All(s => s.Status == DnsCheckStatus.Passed);
}

/// <summary>Business codes carried by DNS check reports. The UI message table must cover every code listed here.</summary>
public static class DnsCheckCodes
{
    // Reports (DnsCheckReport.Code)
    public const string CheckCredential = "CHECK.CREDENTIAL";
    public const string CheckDomain = "CHECK.DOMAIN";

    // Steps (DnsCheckStep.Code), shared by all providers
    public const string StepRegion = "STEP.REGION";
    public const string StepAkAuth = "STEP.AK_AUTH";
    public const string StepZoneFind = "STEP.ZONE_FIND";
    public const string StepRecordList = "STEP.RECORD_LIST";
    public const string StepTxtAdd = "STEP.TXT_ADD";
    public const string StepTxtFind = "STEP.TXT_FIND";
    public const string StepTxtDelete = "STEP.TXT_DELETE";
    public const string StepDnsConfig = "STEP.DNS_CONFIG";
    public const string StepProvider = "STEP.PROVIDER";

    // Error kinds (DnsCheckStep.Args["error_code"])
    public const string ErrHttpForbidden = "ERR.HTTP_FORBIDDEN";
    public const string ErrHttpUnauthorized = "ERR.HTTP_UNAUTHORIZED";
    public const string ErrHttp = "ERR.HTTP";
    public const string ErrNameRepeat = "ERR.NAME_REPEAT";
    public const string ErrNetwork = "ERR.NETWORK";
    public const string ErrCredential = "ERR.CREDENTIAL";
    public const string ErrRegionUnsupported = "ERR.REGION_UNSUPPORTED";
    public const string ErrState = "ERR.STATE";
    public const string ErrUnknown = "ERR.UNKNOWN";
}
