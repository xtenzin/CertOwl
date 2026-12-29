using System.Globalization;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using TencentCloud.Common;
using TencentCloud.Common.Profile;
using TencentCloud.Dnspod.V20210323;
using TencentCloud.Dnspod.V20210323.Models;

namespace CertOwl.Services;

/// <summary>
/// TXT challenge record operations on Tencent Cloud DNSPod (official SDK TencentCloudSDK.DnsPod,
/// API version 2021-03-23). Request and response shapes verified against SDK 3.0.1548 by reflection.
/// Like Alibaba Cloud, DNSPod models a same-name TXT as MULTIPLE single-value rows each with its
/// own RecordId, so "add" = insert a row when the value is absent and "remove" = delete the
/// matching rows. Record writes address the zone by name plus the subdomain prefix (a record's
/// full name is prefix + "." + zone; the zone itself uses prefix "@").
/// DNSPod is a global product addressed through one region (ap-guangzhou): the credential's
/// Region field is not used here, unlike Huawei Cloud. The client profile pins Language=EN_US so
/// provider error messages come back in English, matching the project's English diagnostic baseline.
/// The SDK is natively async, so no Task.Run wrapper is needed.
/// Check results carry business codes plus args only (see <see cref="DnsCheckCodes"/>); the UI
/// owns the wording.
/// </summary>
public class TencentCloudDnsProvider : IDnsProvider, IDnsRecordOperator
{
    // DNSPod free zones enforce a 600s minimum TTL (LimitExceeded.RecordTtlLimit);
    // 600 is also accepted by the paid plans, so one value covers every zone.
    private const ulong TxtTtl = 600;

    // TTL for DDNS A/AAAA records; DNSPod enforces the same 600s minimum for every type.
    private const ulong IpRecordTtl = 600;

    // DNSPod's default record line. CreateRecord must carry it explicitly:
    // the API rejects the call with MissingParameter RecordLine when it is absent.
    private const string TxtRecordLine = "默认";

    // DNSPod reads can lag writes: a just-created row may still be missing from
    // DescribeRecordList for a moment (CreateRecord already returned success). The
    // check's find step re-queries a few times before declaring failure.
    private const int FindAttempts = 3;
    private const int FindRetrySeconds = 2;

    // Transient egress failures (TLS drops) are retried a bounded number of times.
    private const int NetworkRetryAttempts = 3;
    private const int NetworkRetrySeconds = 2;

    // Test seam for the pause between retries; defaults to the real Task.Delay.
    internal Func<TimeSpan, CancellationToken, Task> RetryDelay { get; set; } = Task.Delay;

    // DNSPod serves all accounts through this single region.
    private const string ServiceRegion = "ap-guangzhou";

    // Which hosts to open in the server's egress firewall.
    internal const string NetEndpoints = "dnspod.tencentcloudapi.com";

    // Provider display name passed as an arg; the UI translates provider keys to localized labels itself.
    private const string ProviderName = "Tencent Cloud";

    // Test seam: receives each request object and returns its response (recording fake).
    internal delegate Task<object> SendHandler(object request);

    private readonly ILogger<TencentCloudDnsProvider> _logger;
    private readonly SendHandler? _sender;

    /// <summary>Constructor.</summary>
    /// <param name="logger">Logger.</param>
    public TencentCloudDnsProvider(ILogger<TencentCloudDnsProvider> logger)
    {
        _logger = logger;
    }

    // Test seam: records requests and replays canned responses instead of calling the network.
    internal TencentCloudDnsProvider(ILogger<TencentCloudDnsProvider> logger, SendHandler sender)
        : this(logger)
    {
        _sender = sender;
    }

    /// <inheritdoc />
    public string ProviderType => "tencentcloud";

    /// <inheritdoc />
    public async Task AddTxtAsync(string domain, string recordName, string value, DnsAuthConfig credential, CancellationToken ct = default)
    {
        var zone = await FindZoneDomainAsync(credential, domain, ct);
        var rows = await ListTxtRowsAsync(credential, zone, recordName, ct);
        if (rows.Any(r => SameValue(r.Value, value)))
            return; // same value already present; rows are per-value, nothing to merge
        var resp = await Send<CreateRecordResponse>(credential, new CreateRecordRequest
        {
            Domain = zone,
            SubDomain = AliyunDnsProvider.RecordPrefix(recordName, zone),
            RecordType = "TXT",
            Value = value,
            TTL = TxtTtl,
            RecordLine = TxtRecordLine,
        }, ct);
        _logger.LogInformation("Tencent Cloud TXT row written: {Record} (row id={RowId})", recordName, resp.RecordId);
    }

    /// <inheritdoc />
    public async Task RemoveTxtAsync(string domain, string recordName, string value, DnsAuthConfig credential, CancellationToken ct = default)
    {
        var zone = await FindZoneDomainAsync(credential, domain, ct);
        var rows = await ListTxtRowsAsync(credential, zone, recordName, ct);
        foreach (var row in rows.Where(r => SameValue(r.Value, value)))
            await Send<DeleteRecordResponse>(credential, new DeleteRecordRequest { Domain = zone, RecordId = row.RecordId }, ct);
        // the record itself disappears once its last row is deleted; no extra call exists
    }

    /// <inheritdoc />
    public async Task<DnsCheckReport> CheckCredentialAsync(DnsAuthConfig credential, CancellationToken ct = default)
    {
        var steps = new List<DnsCheckStep>();
        // A cheap identity call: listing domains proves the SecretId/SecretKey signature is accepted.
        // A CAM denial here means the identity is valid (the signature passed the gateway), so it
        // maps like Huawei Cloud's 403: Passed with the missing grant named.
        try
        {
            await Send<DescribeDomainListResponse>(credential, new DescribeDomainListRequest { Limit = 1, Offset = 0 }, ct);
            steps.Add(new DnsCheckStep(DnsCheckCodes.StepAkAuth, DnsCheckStatus.Passed));
        }
        catch (Exception e)
        {
            var (code, args) = DescribeError(e, null, "dnspod:DescribeDomainList");
            if (code == DnsCheckCodes.ErrHttpForbidden)
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepAkAuth, DnsCheckStatus.Passed,
                    new Dictionary<string, string> { ["provider"] = ProviderName, ["missing_action"] = "dnspod:DescribeDomainList" }));
            else
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepAkAuth, DnsCheckStatus.Failed, args));
        }
        return new DnsCheckReport(string.Empty, steps);
    }

    /// <inheritdoc />
    public async Task<DnsCheckReport> CheckDomainAsync(string domain, DnsAuthConfig credential, CancellationToken ct = default)
    {
        var steps = new List<DnsCheckStep>();
        void SkipRest(params string[] codes) =>
            steps.AddRange(codes.Select(c => new DnsCheckStep(c, DnsCheckStatus.Skipped)));

        // 1. locate the hosted zone by walking labels upwards
        var candidates = HuaweiCloudDnsProvider.ZoneCandidates(domain);
        string? zone;
        try
        {
            zone = await FindZoneAsync(credential, candidates, ct);
        }
        catch (Exception e)
        {
            var (_, args) = DescribeError(e, null, "dnspod:DescribeDomainList");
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
            var list = await Send<DescribeRecordListResponse>(credential, new DescribeRecordListRequest { Domain = zone, Limit = 1, Offset = 0 }, ct);
            var args = new Dictionary<string, string> { ["zone_name"] = zone };
            var total = list.RecordCountInfo?.TotalCount;
            if (total > 0)
                args["count"] = total.ToString();
            steps.Add(new DnsCheckStep(DnsCheckCodes.StepRecordList, DnsCheckStatus.Passed, args));
        }
        catch (Exception e)
        {
            var (_, args) = DescribeError(e, null, "dnspod:DescribeRecordList");
            steps.Add(new DnsCheckStep(DnsCheckCodes.StepRecordList, DnsCheckStatus.Failed, args));
        }

        // 3. add a test TXT row (random name, never hits an existing record or _acme-challenge)
        var prefix = $"_certowl-check-{Guid.NewGuid().ToString("N")[..8]}";
        var recordName = $"{prefix}.{IssuanceService.GetBaseDomain(domain)}";
        var value = $"certowl-check-{DateTime.UtcNow:yyyyMMddHHmmss}";
        ulong rowId;
        try
        {
            var add = await Send<CreateRecordResponse>(credential, new CreateRecordRequest
            {
                Domain = zone,
                SubDomain = prefix,
                RecordType = "TXT",
                Value = value,
                TTL = TxtTtl,
                RecordLine = TxtRecordLine,
            }, ct);
            rowId = add.RecordId ?? 0;
            steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtAdd, DnsCheckStatus.Passed, new Dictionary<string, string>
            {
                ["record"] = recordName,
                ["value"] = value,
            }));
        }
        catch (Exception e)
        {
            var (_, args) = DescribeError(e, null, "dnspod:CreateRecord");
            steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtAdd, DnsCheckStatus.Failed, args));
            SkipRest(DnsCheckCodes.StepTxtFind, DnsCheckCodes.StepTxtDelete);
            return new DnsCheckReport(string.Empty, steps);
        }

        // 4. confirm the row exists using the same lookup as issuance; DNSPod is
        // eventually consistent, so re-query a few times before declaring failure
        try
        {
            List<RecordListItem> rows = new();
            var found = false;
            for (var attempt = 1; attempt <= FindAttempts; attempt++)
            {
                rows = await ListTxtRowsAsync(credential, zone, recordName, ct);
                found = rows.Any(r => SameValue(r.Value, value));
                if (found || attempt == FindAttempts)
                    break;
                await RetryDelay(TimeSpan.FromSeconds(FindRetrySeconds), ct);
            }
            if (found)
            {
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtFind, DnsCheckStatus.Passed,
                    new Dictionary<string, string> { ["record"] = recordName }));
            }
            else
            {
                _logger.LogWarning(
                    "Tencent Cloud TXT row not visible after {Attempts} lookups: {Record}; saw {Count} row(s): {Names}",
                    FindAttempts, recordName, rows.Count, string.Join(", ", rows.Select(r => r.Name)));
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtFind, DnsCheckStatus.Failed,
                    new Dictionary<string, string> { ["record"] = recordName, ["provider"] = ProviderName }));
            }
        }
        catch (Exception e)
        {
            var (_, args) = DescribeError(e, null, "dnspod:DescribeRecordList");
            steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtFind, DnsCheckStatus.Failed, args));
        }

        // 5. delete the test row (only the one created here)
        try
        {
            await Send<DeleteRecordResponse>(credential, new DeleteRecordRequest { Domain = zone, RecordId = rowId }, ct);
            steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtDelete, DnsCheckStatus.Passed,
                new Dictionary<string, string> { ["record"] = recordName }));
        }
        catch (Exception e)
        {
            var (_, args) = DescribeError(e, null, "dnspod:DeleteRecord");
            args["record"] = recordName;
            steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtDelete, DnsCheckStatus.Failed, args));
            _logger.LogWarning("Failed to delete Tencent Cloud test TXT row {Record}; it must be removed manually", recordName);
        }
        return new DnsCheckReport(string.Empty, steps);
    }

    /// <inheritdoc />
    public async Task<List<DnsRecordRow>> ListRecordsAsync(string domain, string recordName, DnsAuthConfig credential, CancellationToken ct = default)
    {
        var zone = await FindZoneDomainAsync(credential, domain, ct);
        var prefix = AliyunDnsProvider.RecordPrefix(recordName, zone);
        var rows = new List<DnsRecordRow>();
        ulong offset = 0;
        const ulong size = 200;
        while (true)
        {
            DescribeRecordListResponse resp;
            try
            {
                // RecordType omitted on purpose: list every row under the prefix, whatever its
                // type (rule 32 needs to see conflicting types such as CNAME).
                resp = await Send<DescribeRecordListResponse>(credential, new DescribeRecordListRequest
                {
                    Domain = zone,
                    Subdomain = prefix,
                    Offset = offset,
                    Limit = size,
                }, ct);
            }
            catch (TencentCloudSDKException e) when (e.ErrorCode.Equals("ResourceNotFound.NoDataOfRecord", StringComparison.OrdinalIgnoreCase))
            {
                break; // no row matches: DNSPod answers an empty match with a business error
            }
            var page = resp.RecordList ?? Array.Empty<RecordListItem>();
            foreach (var r in page.Where(r => HuaweiCloudDnsProvider.SameName(r.Name, prefix)))
            {
                // DNSPod row ids are 64-bit unsigned integers; the shared row shape carries them as text.
                var id = (r.RecordId ?? 0).ToString(CultureInfo.InvariantCulture);
                rows.Add(new DnsRecordRow(recordName, r.Type ?? string.Empty, new[] { r.Value ?? string.Empty }, id));
            }
            if ((ulong)page.Length < size)
                break;
            offset += size;
        }
        return rows;
    }

    /// <inheritdoc />
    public async Task CreateRecordAsync(string domain, string recordName, string type, IReadOnlyList<string> values, DnsAuthConfig credential, string? description = null, CancellationToken ct = default)
    {
        if (values.Count == 0)
            throw new ArgumentException("At least one record value is required.", nameof(values));
        var zone = await FindZoneDomainAsync(credential, domain, ct);
        var prefix = AliyunDnsProvider.RecordPrefix(recordName, zone);
        // DNSPod models one row per value: each value gets its own row.
        foreach (var value in values)
        {
            await Send<CreateRecordResponse>(credential, new CreateRecordRequest
            {
                Domain = zone,
                SubDomain = prefix,
                RecordType = type,
                Value = value,
                TTL = IpRecordTtl,
                RecordLine = TxtRecordLine,
                // Remark carries the record description; null leaves the field unset (rule 33).
                Remark = DnsRecordDescription.Clip(description, DnsRecordDescription.CapFor(ProviderType)),
            }, ct);
        }
        _logger.LogInformation("Tencent Cloud DDNS record created: {Record} ({Type}, {Count} rows)", recordName, type, values.Count);
    }

    /// <inheritdoc />
    public async Task UpdateRecordAsync(string domain, string recordName, string type, string recordId, IReadOnlyList<string> values, DnsAuthConfig credential, string? description = null, CancellationToken ct = default)
    {
        if (values.Count != 1)
            throw new ArgumentException("Tencent Cloud rows carry one value each; the update takes exactly one value.", nameof(values));
        if (!ulong.TryParse(recordId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
            throw new ArgumentException($"Record id '{recordId}' is not a Tencent Cloud record id.", nameof(recordId));
        var zone = await FindZoneDomainAsync(credential, domain, ct);
        await Send<ModifyRecordResponse>(credential, new ModifyRecordRequest
        {
            Domain = zone,
            RecordId = id,
            SubDomain = AliyunDnsProvider.RecordPrefix(recordName, zone),
            RecordType = type,
            Value = values[0],
            TTL = IpRecordTtl,
            RecordLine = TxtRecordLine,
            // An empty Remark clears the note on the cloud side (rule 33).
            Remark = DnsRecordDescription.Clip(description, DnsRecordDescription.CapFor(ProviderType)) ?? string.Empty,
        }, ct);
        _logger.LogInformation("Tencent Cloud DDNS record updated: {Record} ({Type}, id={RecordId})", recordName, type, recordId);
    }

    /// <inheritdoc />
    public async Task DeleteRecordAsync(string domain, string recordName, string recordId, DnsAuthConfig credential, CancellationToken ct = default)
    {
        if (!ulong.TryParse(recordId, NumberStyles.Integer, CultureInfo.InvariantCulture, out var id))
            throw new ArgumentException($"Record id '{recordId}' is not a Tencent Cloud record id.", nameof(recordId));
        var zone = await FindZoneDomainAsync(credential, domain, ct);
        await Send<DeleteRecordResponse>(credential, new DeleteRecordRequest { Domain = zone, RecordId = id }, ct);
        _logger.LogInformation("Tencent Cloud DDNS record deleted: {Record} (id={RecordId})", recordName, recordId);
    }

    // Sends one request: through the recording seam in tests, through the SDK client otherwise.
    // Egress TLS drops surface as SDK exceptions without a business ErrorCode; retry those a few
    // times so a transient network blip does not fail an otherwise valid call.
    private async Task<T> Send<T>(DnsAuthConfig credential, object request, CancellationToken ct)
    {
        for (var attempt = 1; ; attempt++)
        {
            try
            {
                if (_sender != null)
                    return (T)await _sender(request);
                return await SendViaSdkAsync<T>(credential, request, ct);
            }
            catch (Exception e) when (attempt < NetworkRetryAttempts && IsTransientNetwork(e))
            {
                _logger.LogWarning("Tencent Cloud {Action} hit a transient network error (attempt {Attempt}/{Max}): {Msg}",
                    request.GetType().Name, attempt, NetworkRetryAttempts, e.Message);
                await RetryDelay(TimeSpan.FromSeconds(NetworkRetrySeconds), ct);
            }
        }
    }

    // True for SDK exceptions that wrap a transport failure and carry no business ErrorCode;
    // API-level errors (RecordLine, CAM denials, ...) are never retried here.
    internal static bool IsTransientNetwork(Exception e) =>
        e is TencentCloudSDKException { ErrorCode: null or "" } t
        && (t.InnerException is System.Net.Http.HttpRequestException or System.Net.Sockets.SocketException);

    // One call through the real SDK client; DNSPod is global, so the region is fixed.
    private async Task<T> SendViaSdkAsync<T>(DnsAuthConfig credential, object request, CancellationToken ct)
    {
        var client = new DnspodClient(
            new Credential { SecretId = credential.AccessKeyId, SecretKey = credential.AccessKeySecret },
            ServiceRegion,
            new ClientProfile { Language = Language.EN_US });
        return request switch
        {
            DescribeDomainListRequest r => (T)(object)await client.DescribeDomainList(r),
            DescribeRecordListRequest r => (T)(object)await client.DescribeRecordList(r),
            CreateRecordRequest r => (T)(object)await client.CreateRecord(r),
            ModifyRecordRequest r => (T)(object)await client.ModifyRecord(r),
            DeleteRecordRequest r => (T)(object)await client.DeleteRecord(r),
            _ => throw new InvalidOperationException($"Unexpected request type {request.GetType().Name}"),
        };
    }

    // Walks the candidate zone names from longest to shortest; DescribeDomainList's Keyword
    // narrows the search, then the list is matched exactly (a keyword hit can be a prefix).
    internal async Task<string?> FindZoneAsync(DnsAuthConfig credential, List<string> candidates, CancellationToken ct)
    {
        foreach (var candidate in candidates)
        {
            var resp = await Send<DescribeDomainListResponse>(credential, new DescribeDomainListRequest { Keyword = candidate, Limit = 20, Offset = 0 }, ct);
            var hit = resp.DomainList?.FirstOrDefault(d => HuaweiCloudDnsProvider.SameName(d.Name, candidate));
            if (hit != null)
                return hit.Name;
        }
        return null;
    }

    private async Task<string> FindZoneDomainAsync(DnsAuthConfig credential, string domain, CancellationToken ct)
    {
        var candidates = HuaweiCloudDnsProvider.ZoneCandidates(domain);
        var zone = await FindZoneAsync(credential, candidates, ct);
        if (zone == null)
            throw new InvalidOperationException($"No hosted zone found on Tencent Cloud for {domain}: tried {string.Join(", ", candidates)} (check the zone exists in this account)");
        return zone;
    }

    // Lists the TXT rows of one full record name (each row carries a single value).
    // The API's Subdomain filter narrows by the host record. DNSPod reports each row's Name as
    // that host record (the prefix, "@" at the zone apex) rather than the full name, so rows
    // are additionally matched against the prefix, not the full record name.
    // A host record with no matching rows is answered with the business error
    // ResourceNotFound.NoDataOfRecord, which reads as an empty result here.
    internal async Task<List<RecordListItem>> ListTxtRowsAsync(DnsAuthConfig credential, string zone, string recordName, CancellationToken ct)
    {
        var prefix = AliyunDnsProvider.RecordPrefix(recordName, zone);
        var rows = new List<RecordListItem>();
        ulong offset = 0;
        const ulong size = 200;
        while (true)
        {
            DescribeRecordListResponse resp;
            try
            {
                resp = await Send<DescribeRecordListResponse>(credential, new DescribeRecordListRequest
                {
                    Domain = zone,
                    Subdomain = prefix,
                    RecordType = "TXT",
                    Offset = offset,
                    Limit = size,
                }, ct);
            }
            catch (TencentCloudSDKException e) when (e.ErrorCode.Equals("ResourceNotFound.NoDataOfRecord", StringComparison.OrdinalIgnoreCase))
            {
                break; // no row matches: DNSPod answers an empty match with a business error
            }
            var page = resp.RecordList ?? Array.Empty<RecordListItem>();
            rows.AddRange(page.Where(r => HuaweiCloudDnsProvider.SameName(r.Name, prefix)));
            if ((ulong)page.Length < size)
                break;
            offset += size;
        }
        return rows;
    }

    /// <summary>Compares TXT values (DNSPod stores them verbatim; tolerate stray quotes from either side).</summary>
    /// <param name="stored">Stored value.</param>
    /// <param name="value">Value to compare.</param>
    /// <returns>True when equal.</returns>
    public static bool SameValue(string? stored, string value) =>
        stored != null && stored.Trim().Trim('"') == value.Trim().Trim('"');

    /// <summary>
    /// Maps a Tencent Cloud SDK exception to the shared error code plus args.
    /// TencentCloudSDKException carries a dotted ErrorCode (AuthFailure.* for signature and key
    /// problems, UnauthorizedOperation for CAM denials) and a RequestId; network failures arrive
    /// as the same exception type wrapping an inner HttpRequestException/SocketException.
    /// All wording lives in the UI message table.
    /// </summary>
    /// <param name="e">Exception.</param>
    /// <param name="region">Unused for DNSPod (global endpoint); kept for the shared shape.</param>
    /// <param name="expectedAction">The grant this step needs.</param>
    /// <param name="netEndpoints">Endpoints for the network hint.</param>
    /// <returns>Error code and args (args also carry <c>error_code</c> so they merge into a failed step directly).</returns>
    public static (string Code, Dictionary<string, string> Args) DescribeError(
        Exception e, string? region, string? expectedAction, string? netEndpoints = null)
    {
        if (e is TencentCloudSDKException t)
        {
            var code = t.ErrorCode ?? string.Empty;
            if (code.StartsWith("AuthFailure.Signature", StringComparison.OrdinalIgnoreCase)
                || code.Equals("AuthFailure.SignatureExpire", StringComparison.OrdinalIgnoreCase))
            {
                var args = CommonArgs(DnsCheckCodes.ErrCredential);
                args["provider_error_code"] = code;
                args["error_detail"] = Clip(t.Message);
                args["request_id"] = t.RequestId ?? string.Empty;
                args["cause"] = "sk";
                return (DnsCheckCodes.ErrCredential, args);
            }
            if (code.Equals("AuthFailure.SecretIdNotFound", StringComparison.OrdinalIgnoreCase)
                || code.Equals("AuthFailure.InvalidSecretId", StringComparison.OrdinalIgnoreCase))
            {
                var args = CommonArgs(DnsCheckCodes.ErrCredential);
                args["provider_error_code"] = code;
                args["error_detail"] = Clip(t.Message);
                args["request_id"] = t.RequestId ?? string.Empty;
                args["cause"] = "ak";
                return (DnsCheckCodes.ErrCredential, args);
            }
            if (code.Equals("UnauthorizedOperation", StringComparison.OrdinalIgnoreCase)
                || code.Equals("AuthFailure.UnauthorizedOperation", StringComparison.OrdinalIgnoreCase)
                || code.Equals("AccessDenied", StringComparison.OrdinalIgnoreCase))
            {
                var args = CommonArgs(DnsCheckCodes.ErrHttpForbidden);
                args["provider_error_code"] = code;
                args["error_detail"] = Clip(t.Message);
                args["request_id"] = t.RequestId ?? string.Empty;
                if (expectedAction != null)
                    args["action"] = expectedAction;
                return (DnsCheckCodes.ErrHttpForbidden, args);
            }
            if (e.InnerException is System.Net.Http.HttpRequestException or System.Net.Sockets.SocketException
                || (string.IsNullOrEmpty(code) && e.InnerException != null))
            {
                var args = CommonArgs(DnsCheckCodes.ErrNetwork);
                args["provider_error_code"] = code;
                args["error_detail"] = Clip(t.Message);
                args["endpoints"] = netEndpoints ?? NetEndpoints;
                return (DnsCheckCodes.ErrNetwork, args);
            }
            {
                var args = CommonArgs(DnsCheckCodes.ErrHttp);
                args["provider_error_code"] = code;
                args["error_detail"] = Clip(t.Message);
                args["request_id"] = t.RequestId ?? string.Empty;
                return (DnsCheckCodes.ErrHttp, args);
            }
        }
        if (e is InvalidOperationException)
        {
            var args = CommonArgs(DnsCheckCodes.ErrState);
            args["error_detail"] = e.Message;
            return (DnsCheckCodes.ErrState, args);
        }
        if (e.InnerException is System.Net.Http.HttpRequestException or System.Net.Sockets.SocketException)
        {
            var args = CommonArgs(DnsCheckCodes.ErrNetwork);
            args["error_detail"] = Clip(e.Message);
            args["endpoints"] = netEndpoints ?? NetEndpoints;
            return (DnsCheckCodes.ErrNetwork, args);
        }
        {
            var args = CommonArgs(DnsCheckCodes.ErrUnknown);
            args["error_type"] = e.GetType().Name;
            args["error_detail"] = Clip(e.Message);
            return (DnsCheckCodes.ErrUnknown, args);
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
