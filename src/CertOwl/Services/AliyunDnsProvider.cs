using Aliyun.Acs.Alidns.Model.V20150109;
using Aliyun.Acs.Core;
using Aliyun.Acs.Core.Exceptions;
using Aliyun.Acs.Core.Profile;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using CoreHttpRequest = Aliyun.Acs.Core.Http.HttpRequest;

namespace CertOwl.Services;

/// <summary>
/// TXT challenge record operations on Alibaba Cloud DNS (official SDK aliyun-net-sdk-alidns,
/// API version 2015-01-09; the V2 SDK family has no Alidns package). Request and response
/// shapes verified against SDK 2.6.32 by reflection.
/// Alibaba Cloud models a same-name TXT as MULTIPLE single-value rows, each with its own
/// RecordId (unlike Huawei Cloud's one-row-many-values), so "add" = insert a row when the value
/// is absent and "remove" = delete the matching rows; the record disappears with its last row.
/// Record writes need the zone (root domain) plus the RR prefix; the zone is located by walking
/// labels upwards over DescribeDomains (a subdomain can be its own hosted zone).
/// Alidns is a central service (single endpoint alidns.aliyuncs.com): the credential's Region
/// field is not used here, unlike Huawei Cloud. The record value property is literally named
/// _Value in this SDK; values are stored verbatim (no quoting).
/// The SDK is synchronous; calls run in Task.Run to keep the async signatures. Issuance itself
/// is low-frequency, so blocking a thread-pool thread is acceptable.
/// Check results carry business codes plus args only (see <see cref="DnsCheckCodes"/>); the UI
/// owns the wording.
/// </summary>
public class AliyunDnsProvider : IDnsProvider, IDnsRecordOperator
{
    // Alidns enforces a 600-86400s TTL range and rejects 300; 600 is the minimum,
    // the same value the Tencent Cloud provider uses for its 600s-minimum zones.
    private const long TxtTtl = 600;

    // TTL for DDNS A/AAAA records; Alidns enforces the same 600s minimum for every type.
    private const long IpRecordTtl = 600;

    // Alidns read models can lag writes: a just-created row may still be missing
    // from record queries for a moment. The check's find step re-queries a few
    // times before declaring failure, like the Tencent Cloud provider does.
    private const int FindAttempts = 3;
    private const int FindRetrySeconds = 2;

    // Test seam for the pause between find lookups; the check body runs
    // synchronously inside Task.Run, so the default pause blocks the thread.
    internal Action<TimeSpan> FindPause { get; set; } = ts => Thread.Sleep(ts);

    // Central-service profile region: only resolves the endpoint map (alidns.aliyuncs.com),
    // not a user-facing setting; the credential's Region is not used by Alidns.
    private const string ProfileRegion = "cn-hangzhou";

    // Which hosts to open in the server's egress firewall.
    internal const string NetEndpoints = "alidns.aliyuncs.com";

    // Provider display name passed as an arg; the UI translates provider keys to localized labels itself.
    private const string ProviderName = "Alibaba Cloud";

    // Test seam: receives each request object and returns its response (recording fake).
    // The V1 core has no bare AcsRequest — the generic AcsRequest<TResponse> derives from
    // HttpRequest, so the erased delegate takes HttpRequest.
    internal delegate object SendHandler(CoreHttpRequest request);

    private readonly ILogger<AliyunDnsProvider> _logger;
    private readonly SendHandler? _sender;

    /// <summary>Constructor.</summary>
    /// <param name="logger">Logger.</param>
    public AliyunDnsProvider(ILogger<AliyunDnsProvider> logger)
    {
        _logger = logger;
    }

    // Test seam: records requests and replays canned responses instead of calling the network.
    internal AliyunDnsProvider(ILogger<AliyunDnsProvider> logger, SendHandler sender)
        : this(logger)
    {
        _sender = sender;
    }

    /// <inheritdoc />
    public string ProviderType => "aliyun";

    /// <inheritdoc />
    public Task AddTxtAsync(string domain, string recordName, string value, DnsAuthConfig credential, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var zone = FindZoneDomain(credential, domain);
            var rows = ListTxtRows(credential, zone, recordName);
            if (rows.Any(r => SameValue(r._Value, value)))
                return; // same value already present; rows are per-value, nothing to merge
            var resp = Send<AddDomainRecordResponse>(credential, new AddDomainRecordRequest
            {
                DomainName = zone,
                RR = RecordPrefix(recordName, zone),
                Type = "TXT",
                _Value = value,
                TTL = TxtTtl,
                Line = "default",
            });
            _logger.LogInformation("Alibaba Cloud TXT row written: {Record} (row id={RowId})", recordName, resp.RecordId);
        }, ct);
    }

    /// <inheritdoc />
    public Task RemoveTxtAsync(string domain, string recordName, string value, DnsAuthConfig credential, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var zone = FindZoneDomain(credential, domain);
            var rows = ListTxtRows(credential, zone, recordName);
            foreach (var row in rows.Where(r => SameValue(r._Value, value)))
                Send<DeleteDomainRecordResponse>(credential, new DeleteDomainRecordRequest { RecordId = row.RecordId });
            // the record itself disappears once its last row is deleted; no extra call exists
        }, ct);
    }

    /// <inheritdoc />
    public Task<DnsCheckReport> CheckCredentialAsync(DnsAuthConfig credential, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var steps = new List<DnsCheckStep>();
            // A cheap identity call: listing domains proves the AK/SK signature is accepted.
            // A RAM denial here means the identity is valid (the signature passed the gateway),
            // so it maps like Huawei Cloud's 403: Passed with the missing grant named.
            try
            {
                Send<DescribeDomainsResponse>(credential, new DescribeDomainsRequest { PageSize = 1, PageNumber = 1 });
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepAkAuth, DnsCheckStatus.Passed));
            }
            catch (Exception e)
            {
                var (code, args) = DescribeError(e, null, "alidns:DescribeDomains");
                if (code == DnsCheckCodes.ErrHttpForbidden)
                    steps.Add(new DnsCheckStep(DnsCheckCodes.StepAkAuth, DnsCheckStatus.Passed,
                        new Dictionary<string, string> { ["provider"] = ProviderName, ["missing_action"] = "alidns:DescribeDomains" }));
                else
                    steps.Add(new DnsCheckStep(DnsCheckCodes.StepAkAuth, DnsCheckStatus.Failed, args));
            }
            return new DnsCheckReport(string.Empty, steps);
        }, ct);
    }

    /// <inheritdoc />
    public Task<DnsCheckReport> CheckDomainAsync(string domain, DnsAuthConfig credential, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var steps = new List<DnsCheckStep>();
            void SkipRest(params string[] codes) =>
                steps.AddRange(codes.Select(c => new DnsCheckStep(c, DnsCheckStatus.Skipped)));

            // 1. locate the hosted zone by walking labels upwards
            var candidates = HuaweiCloudDnsProvider.ZoneCandidates(domain);
            string? zone;
            try
            {
                zone = FindZone(credential, candidates);
            }
            catch (Exception e)
            {
                var (_, args) = DescribeError(e, null, "alidns:DescribeDomains");
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepZoneFind, DnsCheckStatus.Failed, args));
                SkipRest(DnsCheckCodes.StepRecordList, DnsCheckCodes.StepTxtAdd, DnsCheckCodes.StepTxtFind, DnsCheckCodes.StepTxtDelete);
                return new DnsCheckReport(string.Empty, steps);
            }
            if (zone == null)
            {
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepZoneFind, DnsCheckStatus.Failed, new Dictionary<string, string>
                {
                    ["tried"] = string.Join(", ", candidates),
                    ["provider"] = ProviderName,
                }));
                SkipRest(DnsCheckCodes.StepRecordList, DnsCheckCodes.StepTxtAdd, DnsCheckCodes.StepTxtFind, DnsCheckCodes.StepTxtDelete);
                return new DnsCheckReport(string.Empty, steps);
            }
            steps.Add(new DnsCheckStep(DnsCheckCodes.StepZoneFind, DnsCheckStatus.Passed, new Dictionary<string, string>
            {
                ["domain"] = domain,
                ["zone_name"] = zone,
                ["zone_id"] = zone,
            }));

            // 2. list records (a failure here does not block per-row add/delete; keep going so one run lists every missing grant)
            try
            {
                var list = Send<DescribeDomainRecordsResponse>(credential, new DescribeDomainRecordsRequest
                {
                    DomainName = zone,
                    PageSize = 1,
                    PageNumber = 1,
                });
                var args = new Dictionary<string, string> { ["zone_name"] = zone };
                if ((list.TotalCount ?? 0) > 0)
                    args["count"] = (list.TotalCount ?? 0).ToString();
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepRecordList, DnsCheckStatus.Passed, args));
            }
            catch (Exception e)
            {
                var (_, args) = DescribeError(e, null, "alidns:DescribeDomainRecords");
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepRecordList, DnsCheckStatus.Failed, args));
            }

            // 3. add a test TXT row (random name, never hits an existing record or _acme-challenge)
            var recordName = $"_certowl-check-{Guid.NewGuid().ToString("N")[..8]}.{IssuanceService.GetBaseDomain(domain)}";
            var value = $"certowl-check-{DateTime.UtcNow:yyyyMMddHHmmss}";
            string rowId;
            try
            {
                var add = Send<AddDomainRecordResponse>(credential, new AddDomainRecordRequest
                {
                    DomainName = zone,
                    RR = RecordPrefix(recordName, zone),
                    Type = "TXT",
                    _Value = value,
                    TTL = TxtTtl,
                    Line = "default",
                });
                rowId = add.RecordId;
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtAdd, DnsCheckStatus.Passed, new Dictionary<string, string>
                {
                    ["record"] = recordName,
                    ["value"] = value,
                }));
            }
            catch (Exception e)
            {
                var (_, args) = DescribeError(e, null, "alidns:AddDomainRecord");
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtAdd, DnsCheckStatus.Failed, args));
                SkipRest(DnsCheckCodes.StepTxtFind, DnsCheckCodes.StepTxtDelete);
                return new DnsCheckReport(string.Empty, steps);
            }

            // 4. confirm the row exists using the same lookup as issuance; alidns read
            //    models can lag writes, so re-query a few times before declaring failure
            try
            {
                var rows = new List<DescribeDomainRecordsResponse.DescribeDomainRecords_Record>();
                var found = false;
                for (var attempt = 1; attempt <= FindAttempts; attempt++)
                {
                    rows = ListTxtRows(credential, zone, recordName);
                    found = rows.Any(r => SameValue(r._Value, value));
                    if (found || attempt == FindAttempts)
                        break;
                    FindPause(TimeSpan.FromSeconds(FindRetrySeconds));
                }
                if (found)
                    steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtFind, DnsCheckStatus.Passed,
                        new Dictionary<string, string> { ["record"] = recordName }));
                else
                {
                    _logger.LogWarning(
                        "Alibaba Cloud TXT row not visible after {Attempts} lookups: {Record}; saw {Count} row(s)",
                        FindAttempts, recordName, rows.Count);
                    steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtFind, DnsCheckStatus.Failed,
                        new Dictionary<string, string> { ["record"] = recordName, ["provider"] = ProviderName }));
                }
            }
            catch (Exception e)
            {
                var (_, args) = DescribeError(e, null, "alidns:DescribeDomainRecords");
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtFind, DnsCheckStatus.Failed, args));
            }

            // 5. delete the test row (only the one created here)
            try
            {
                Send<DeleteDomainRecordResponse>(credential, new DeleteDomainRecordRequest { RecordId = rowId });
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtDelete, DnsCheckStatus.Passed,
                    new Dictionary<string, string> { ["record"] = recordName }));
            }
            catch (Exception e)
            {
                var (_, args) = DescribeError(e, null, "alidns:DeleteDomainRecord");
                args["record"] = recordName;
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtDelete, DnsCheckStatus.Failed, args));
                _logger.LogWarning("Failed to delete Alibaba Cloud test TXT row {Record}; it must be removed manually", recordName);
            }
            return new DnsCheckReport(string.Empty, steps);
        }, ct);
    }

    /// <inheritdoc />
    public Task<List<DnsRecordRow>> ListRecordsAsync(string domain, string recordName, DnsAuthConfig credential, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var zone = FindZoneDomain(credential, domain);
            var prefix = RecordPrefix(recordName, zone);
            var rows = new List<DnsRecordRow>();
            var page = 1L;
            const long size = 500;
            while (true)
            {
                // Type omitted on purpose: list every row under the prefix, whatever its type
                // (rule 32 needs to see conflicting types such as CNAME).
                var resp = Send<DescribeDomainRecordsResponse>(credential, new DescribeDomainRecordsRequest
                {
                    DomainName = zone,
                    KeyWord = prefix,
                    SearchMode = "EXACT",
                    PageNumber = page,
                    PageSize = size,
                });
                var pageRows = resp.DomainRecords ?? new List<DescribeDomainRecordsResponse.DescribeDomainRecords_Record>();
                foreach (var r in pageRows.Where(r => HuaweiCloudDnsProvider.SameName(r.RR, prefix)))
                    rows.Add(new DnsRecordRow(recordName, r.Type ?? string.Empty, new[] { r._Value ?? string.Empty }, r.RecordId ?? string.Empty));
                if (page * size >= (resp.TotalCount ?? 0) || pageRows.Count == 0)
                    break;
                page++;
            }
            return rows;
        }, ct);
    }

    /// <inheritdoc />
    // The description parameter is accepted for interface symmetry only: the Alibaba Cloud record
    // API carries no description field (rule 33), so nothing is sent for it.
    public Task CreateRecordAsync(string domain, string recordName, string type, IReadOnlyList<string> values, DnsAuthConfig credential, string? description = null, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            if (values.Count == 0)
                throw new ArgumentException("At least one record value is required.", nameof(values));
            var zone = FindZoneDomain(credential, domain);
            var rr = RecordPrefix(recordName, zone);
            // Alidns models one row per value: each value gets its own row.
            foreach (var value in values)
            {
                Send<AddDomainRecordResponse>(credential, new AddDomainRecordRequest
                {
                    DomainName = zone,
                    RR = rr,
                    Type = type,
                    _Value = value,
                    TTL = IpRecordTtl,
                    Line = "default",
                });
            }
            _logger.LogInformation("Alibaba Cloud DDNS record created: {Record} ({Type}, {Count} rows)", recordName, type, values.Count);
        }, ct);
    }

    /// <inheritdoc />
    // The description parameter is accepted for interface symmetry only: the Alibaba Cloud record
    // API carries no description field (rule 33), so nothing is sent for it.
    public Task UpdateRecordAsync(string domain, string recordName, string type, string recordId, IReadOnlyList<string> values, DnsAuthConfig credential, string? description = null, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            if (values.Count != 1)
                throw new ArgumentException("Alibaba Cloud rows carry one value each; the update takes exactly one value.", nameof(values));
            var zone = FindZoneDomain(credential, domain);
            Send<UpdateDomainRecordResponse>(credential, new UpdateDomainRecordRequest
            {
                RecordId = recordId,
                RR = RecordPrefix(recordName, zone),
                Type = type,
                _Value = values[0],
                TTL = IpRecordTtl,
                Line = "default",
            });
            _logger.LogInformation("Alibaba Cloud DDNS record updated: {Record} ({Type}, id={RecordId})", recordName, type, recordId);
        }, ct);
    }

    /// <inheritdoc />
    public Task DeleteRecordAsync(string domain, string recordName, string recordId, DnsAuthConfig credential, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            Send<DeleteDomainRecordResponse>(credential, new DeleteDomainRecordRequest { RecordId = recordId });
            _logger.LogInformation("Alibaba Cloud DDNS record deleted: {Record} (id={RecordId})", recordName, recordId);
        }, ct);
    }

    // Sends one request: through the recording seam in tests, through the SDK client otherwise.
    // Alidns is central: the profile region only picks the endpoint map; the credential's
    // Region field is not required for this provider.
    private T Send<T>(DnsAuthConfig credential, AcsRequest<T> request)
        where T : AcsResponse
    {
        if (_sender != null)
            return (T)_sender(request);
        var client = new DefaultAcsClient(DefaultProfile.GetProfile(ProfileRegion, credential.AccessKeyId, credential.AccessKeySecret));
        return client.GetAcsResponse(request);
    }

    // Walks the candidate zone names from longest to shortest; a hosted domain matches exactly.
    internal string? FindZone(DnsAuthConfig credential, List<string> candidates)
    {
        foreach (var candidate in candidates)
        {
            var resp = Send<DescribeDomainsResponse>(credential, new DescribeDomainsRequest
            {
                KeyWord = candidate,
                SearchMode = "EXACT",
                PageSize = 10,
                PageNumber = 1,
            });
            var hit = resp.Domains?.FirstOrDefault(d => HuaweiCloudDnsProvider.SameName(d.DomainName, candidate));
            if (hit != null)
                return hit.DomainName;
        }
        return null;
    }

    private string FindZoneDomain(DnsAuthConfig credential, string domain)
    {
        var candidates = HuaweiCloudDnsProvider.ZoneCandidates(domain);
        var zone = FindZone(credential, candidates);
        if (zone == null)
            throw new InvalidOperationException($"No hosted zone found on Alibaba Cloud for {domain}: tried {string.Join(", ", candidates)} (check the zone exists in this account)");
        return zone;
    }

    // Lists the TXT rows of one full record name (each row carries a single value).
    // The legacy DescribeSubDomainRecords exact-FQDN lookup missed a just-written row
    // in a live check, so the query mirrors the Tencent Cloud provider: ask the zone
    // for TXT records narrowed by the RR prefix (EXACT) and match the RR client-side.
    internal List<DescribeDomainRecordsResponse.DescribeDomainRecords_Record> ListTxtRows(DnsAuthConfig credential, string zone, string recordName)
    {
        var prefix = RecordPrefix(recordName, zone);
        var rows = new List<DescribeDomainRecordsResponse.DescribeDomainRecords_Record>();
        var page = 1L;
        const long size = 500;
        while (true)
        {
            var resp = Send<DescribeDomainRecordsResponse>(credential, new DescribeDomainRecordsRequest
            {
                DomainName = zone,
                KeyWord = prefix,
                SearchMode = "EXACT",
                Type = "TXT",
                PageNumber = page,
                PageSize = size,
            });
            var pageRows = resp.DomainRecords ?? new List<DescribeDomainRecordsResponse.DescribeDomainRecords_Record>();
            rows.AddRange(pageRows.Where(r => HuaweiCloudDnsProvider.SameName(r.RR, prefix)));
            if (page * size >= (resp.TotalCount ?? 0) || pageRows.Count == 0)
                break;
            page++;
        }
        return rows;
    }

    /// <summary>RR prefix of a record name inside a zone: _acme-challenge.example.com in example.com → _acme-challenge; the apex itself → @.</summary>
    /// <param name="recordName">Full record name.</param>
    /// <param name="zone">Zone (root domain).</param>
    /// <returns>The RR value Alibaba Cloud expects.</returns>
    public static string RecordPrefix(string recordName, string zone)
    {
        var name = recordName.Trim().TrimEnd('.').ToLowerInvariant();
        var root = zone.Trim().TrimEnd('.').ToLowerInvariant();
        if (name == root)
            return "@";
        if (name.EndsWith("." + root))
            return name[..(name.Length - root.Length - 1)];
        throw new InvalidOperationException($"Record {recordName} does not belong to zone {zone}");
    }

    /// <summary>Compares TXT values (Alibaba Cloud stores them verbatim; tolerate stray quotes from either side).</summary>
    /// <param name="stored">Stored value.</param>
    /// <param name="value">Value to compare.</param>
    /// <returns>True when equal.</returns>
    public static bool SameValue(string? stored, string value) =>
        stored != null && stored.Trim().Trim('"') == value.Trim().Trim('"');

    /// <summary>
    /// Maps an Alibaba Cloud SDK exception to the shared error code plus args.
    /// The V1 SDK raises ClientException (client side: network, throttling) and its derived
    /// ServerException (gateway/business codes, e.g. SignatureDoesNotMatch, Forbidden.RAM).
    /// RAM denial carries no action name in the message, so the caller's expectedAction is the
    /// grant hint. All wording lives in the UI message table.
    /// </summary>
    /// <param name="e">Exception.</param>
    /// <param name="region">Unused for Alidns (central endpoint); kept for the shared shape.</param>
    /// <param name="expectedAction">The grant this step needs.</param>
    /// <param name="netEndpoints">Endpoints for the network hint.</param>
    /// <returns>Error code and args (args also carry <c>error_code</c> so they merge into a failed step directly).</returns>
    public static (string Code, Dictionary<string, string> Args) DescribeError(
        Exception e, string? region, string? expectedAction, string? netEndpoints = null)
    {
        switch (e)
        {
            case ServerException s when s.ErrorCode is "Forbidden" or "Forbidden.RAM" or "NoPermission"
                || (s.ErrorCode?.StartsWith("Forbidden.", StringComparison.OrdinalIgnoreCase) ?? false):
                {
                    var args = CommonArgs(DnsCheckCodes.ErrHttpForbidden);
                    args["provider_error_code"] = s.ErrorCode ?? string.Empty;
                    args["error_detail"] = Clip(s.ErrorMessage);
                    args["request_id"] = s.RequestId ?? string.Empty;
                    if (expectedAction != null)
                        args["action"] = expectedAction;
                    return (DnsCheckCodes.ErrHttpForbidden, args);
                }
            case ServerException s when s.ErrorCode is "SignatureDoesNotMatch"
                || (s.ErrorCode?.StartsWith("InvalidAccessKeyId", StringComparison.OrdinalIgnoreCase) ?? false):
                {
                    var args = CommonArgs(DnsCheckCodes.ErrCredential);
                    args["provider_error_code"] = s.ErrorCode ?? string.Empty;
                    args["error_detail"] = Clip(s.ErrorMessage);
                    args["request_id"] = s.RequestId ?? string.Empty;
                    args["cause"] = s.ErrorCode == "SignatureDoesNotMatch" ? "sk" : "ak";
                    return (DnsCheckCodes.ErrCredential, args);
                }
            case ServerException s:
                {
                    var args = CommonArgs(DnsCheckCodes.ErrHttp);
                    args["provider_error_code"] = s.ErrorCode ?? string.Empty;
                    args["error_detail"] = Clip(s.ErrorMessage);
                    args["request_id"] = s.RequestId ?? string.Empty;
                    return (DnsCheckCodes.ErrHttp, args);
                }
            case ClientException c when c.ErrorCode is "SDK.ServerUnreachable" or "SDK.HttpError"
                or "SDK.CanNotResolveEndpoint"
                || (c.ErrorCode?.Contains("Timeout", StringComparison.OrdinalIgnoreCase) ?? false):
                {
                    var args = CommonArgs(DnsCheckCodes.ErrNetwork);
                    args["provider_error_code"] = c.ErrorCode ?? string.Empty;
                    args["error_detail"] = Clip(c.ErrorMessage);
                    args["endpoints"] = netEndpoints ?? NetEndpoints;
                    return (DnsCheckCodes.ErrNetwork, args);
                }
            case ClientException c when c.ErrorCode is "SignatureDoesNotMatch":
                {
                    var args = CommonArgs(DnsCheckCodes.ErrCredential);
                    args["provider_error_code"] = c.ErrorCode;
                    args["error_detail"] = Clip(c.ErrorMessage);
                    args["cause"] = "sk";
                    return (DnsCheckCodes.ErrCredential, args);
                }
            case ClientException c when c.ErrorCode is "InvalidRegionId" or "InvalidRegionId.NotFound":
                {
                    var args = CommonArgs(DnsCheckCodes.ErrRegionUnsupported);
                    args["provider_error_code"] = c.ErrorCode;
                    args["region"] = string.IsNullOrWhiteSpace(region) ? ProfileRegion : region;
                    return (DnsCheckCodes.ErrRegionUnsupported, args);
                }
            case ClientException c:
                {
                    var args = CommonArgs(DnsCheckCodes.ErrUnknown);
                    args["provider_error_code"] = c.ErrorCode ?? string.Empty;
                    args["error_detail"] = Clip(c.ErrorMessage);
                    args["request_id"] = c.RequestId ?? string.Empty;
                    return (DnsCheckCodes.ErrUnknown, args);
                }
            case InvalidOperationException:
                {
                    var args = CommonArgs(DnsCheckCodes.ErrState);
                    args["error_detail"] = e.Message;
                    return (DnsCheckCodes.ErrState, args);
                }
            default:
                {
                    var args = CommonArgs(DnsCheckCodes.ErrUnknown);
                    args["error_type"] = e.GetType().Name;
                    args["error_detail"] = Clip(e.Message);
                    return (DnsCheckCodes.ErrUnknown, args);
                }
        }
    }

    private static Dictionary<string, string> CommonArgs(string code) =>
        new() { ["error_code"] = code, ["provider"] = ProviderName };

    private static string Clip(string? message)
    {
        var text = (message ?? string.Empty).Trim();
        return text.Length > 300 ? text[..300] + "…" : text;
    }
}
