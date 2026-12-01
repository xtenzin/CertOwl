using System.Collections.Generic;
using System.Linq;
using CertOwl.Services;

namespace CertOwl.Controllers;

/// <summary>API response for a DNS check result. Status is a lowercase string (passed/failed/skipped); enum ordinals are not exposed. Codes and args are machine-readable by design — display wording is the client's job.</summary>
public static class DnsCheckReportResponse
{
    /// <summary>Converts a check report into the API response object.</summary>
    /// <param name="report">Check report.</param>
    /// <returns>Response object.</returns>
    public static object From(DnsCheckReport report) => new
    {
        report.Code,
        report.Success,
        report.Args,
        Steps = report.Steps.Select(s => new
        {
            s.Code,
            Status = s.Status.ToString().ToLowerInvariant(),
            s.Args
        }).ToList()
    };
}
