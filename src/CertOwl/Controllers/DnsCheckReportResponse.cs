using System.Collections.Generic;
using System.Linq;
using CertOwl.Core.Models;
using CertOwl.Services;

namespace CertOwl.Controllers;

/// <summary>API response for a DNS check result. Status is a lowercase string (passed/failed/skipped); enum ordinals are not exposed. Codes and args are machine-readable by design — display wording is the client's job.</summary>
public static class DnsCheckReportResponse
{
    /// <summary>Converts one or more check reports into the API response object. A single report
    /// keeps the historical shape (an object); several reports become a list, so multi-target
    /// sync answers stay backwards compatible for single-target callers.</summary>
    /// <param name="reports">Check reports, in execution order.</param>
    /// <returns>Response object.</returns>
    public static object FromMany(IReadOnlyList<DnsCheckReport> reports) =>
        reports.Count == 1 ? From(reports[0]) : reports.Select(From).ToList();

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
