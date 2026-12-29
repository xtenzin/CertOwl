using System.Text.RegularExpressions;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using HuaweiCloud.SDK.Core;
using HuaweiCloud.SDK.Core.Auth;
using HuaweiCloud.SDK.Dns.V2;
using HuaweiCloud.SDK.Dns.V2.Model;

namespace CertOwl.Services;

/// <summary>
/// TXT challenge record operations on Huawei Cloud DNS (official .NET SDK, AK/SK signing).
/// Request shapes were verified against SDK 3.1.216 by reflection:
/// ListPublicZones returns Zones=PublicZoneResp(Id,Name); listing uses ListRecordSetsByZoneRequest(ZoneId,Name,Type);
/// the Update body class is UpdateRecordSetReq (not the Create-style RequestBody); Delete takes (ZoneId,RecordsetId).
/// A same-name TXT record set is a single row with a value array on Huawei Cloud, so "add" = merge the value and
/// write back, "remove" = drop the value or delete the whole row.
/// Zone names and record names returned by Huawei Cloud carry a trailing dot, TXT values carry double quotes;
/// both are normalized before comparison and quoted uniformly on write.
/// The user-entered domain may be a subdomain (test.example.com) while the zone is the root domain (example.com.),
/// so zones are looked up label by label upwards.
/// Permissions: locating a zone by name needs dns:zone:list (resource must be *); listing, creating, updating and
/// deleting record sets within a zone need dns:recordset:list / create / update / delete, which can be scoped to that zone.
/// The SDK is synchronous; calls are wrapped in Task.Run to keep the async signatures. Issuance itself is low-frequency,
/// so blocking a thread-pool thread is acceptable.
/// Check results carry business codes plus args only (see <see cref="DnsCheckCodes"/>); the UI owns the wording.
/// </summary>
public class HuaweiCloudDnsProvider : IDnsProvider, IDnsRecordOperator
{
    private const int TxtTtl = 300;

    // TTL for DDNS A/AAAA records; Huawei Cloud accepts the same minimum for every type.
    private const int IpRecordTtl = 300;

    // Provider display name passed as an arg; the UI translates provider keys to localized labels itself.
    private const string ProviderName = "Huawei Cloud";

    /// <summary>Marker written as the record-set description when the record carries none (rule 33).</summary>
    private const string DefaultDescription = "managed by CertOwl DDNS";

    // Huawei Cloud IAM 403 message: ... is not authorized to perform: dns:zone:list on resource: dns::xxx:zone:* because ...
    private static readonly Regex DeniedAction = new(
        @"perform:\s*(?<action>[\w:\-\*]+)\s+on resource:\s*(?<resource>\S+)",
        RegexOptions.Compiled);

    private readonly ILogger<HuaweiCloudDnsProvider> _logger;

    /// <summary>Constructor.</summary>
    /// <param name="logger">Logger.</param>
    public HuaweiCloudDnsProvider(ILogger<HuaweiCloudDnsProvider> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public string ProviderType => "huaweicloud";

    /// <inheritdoc />
    public Task AddTxtAsync(string domain, string recordName, string value, DnsAuthConfig credential, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var client = BuildClient(credential);
            var zoneId = FindZoneId(client, credential, domain);
            var existing = FindTxtRecordSet(client, zoneId, recordName);
            var values = MergeValue(existing?.Records, value);
            if (existing == null)
            {
                CreateTxt(client, zoneId, recordName, values, "certowl dns-01");
            }
            else
            {
                UpdateTxt(client, zoneId, existing.Id, recordName, existing.Ttl ?? TxtTtl, values);
            }
            _logger.LogInformation("Huawei Cloud TXT record written: {Record} ({Count} values)", recordName, values.Count);
        }, ct);
    }

    /// <inheritdoc />
    public Task RemoveTxtAsync(string domain, string recordName, string value, DnsAuthConfig credential, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var client = BuildClient(credential);
            var zoneId = FindZoneId(client, credential, domain);
            var existing = FindTxtRecordSet(client, zoneId, recordName);
            if (existing == null)
                return;
            var values = RemoveValue(existing.Records, value);
            if (values.Count == 0)
            {
                client.DeleteRecordSet(new DeleteRecordSetRequest { ZoneId = zoneId, RecordsetId = existing.Id });
            }
            else
            {
                UpdateTxt(client, zoneId, existing.Id, recordName, existing.Ttl ?? TxtTtl, values);
            }
        }, ct);
    }

    /// <inheritdoc />
    public Task<DnsCheckReport> CheckCredentialAsync(DnsAuthConfig credential, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var steps = new List<DnsCheckStep>();
            if (!TryBuildClient(credential, steps, out var client))
            {
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepAkAuth, DnsCheckStatus.Skipped));
                return new DnsCheckReport(string.Empty, steps);
            }

            // Huawei Cloud has no dedicated "verify AK" call: the SDK first exchanges AK/SK with IAM for a project id,
            // so a wrong signature or AK fails there. A later DNS 403 means the identity was recognized but this call
            // is not authorized — the identity itself is still valid.
            try
            {
                client.ListPublicZones(new ListPublicZonesRequest { Limit = 1 });
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepAkAuth, DnsCheckStatus.Passed));
            }
            catch (ServiceResponseException e) when (e.HttpStatusCode == 403)
            {
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepAkAuth, DnsCheckStatus.Passed,
                    new Dictionary<string, string> { ["provider"] = ProviderName, ["missing_action"] = "dns:zone:list" }));
            }
            catch (Exception e)
            {
                var (_, args) = DescribeError(e, credential.Region, null);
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

            if (!TryBuildClient(credential, steps, out var client))
            {
                SkipRest(DnsCheckCodes.StepZoneFind, DnsCheckCodes.StepRecordList, DnsCheckCodes.StepTxtAdd, DnsCheckCodes.StepTxtFind, DnsCheckCodes.StepTxtDelete);
                return new DnsCheckReport(string.Empty, steps);
            }

            // 1. Walk labels upwards to find the zone
            PublicZoneResp? zone;
            List<string> tried;
            try
            {
                (zone, tried) = FindZone(client, domain);
            }
            catch (Exception e)
            {
                var (_, args) = DescribeError(e, credential.Region, "dns:zone:list");
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepZoneFind, DnsCheckStatus.Failed, args));
                SkipRest(DnsCheckCodes.StepRecordList, DnsCheckCodes.StepTxtAdd, DnsCheckCodes.StepTxtFind, DnsCheckCodes.StepTxtDelete);
                return new DnsCheckReport(string.Empty, steps);
            }
            if (zone == null)
            {
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepZoneFind, DnsCheckStatus.Failed, new Dictionary<string, string>
                {
                    ["tried"] = string.Join(", ", tried),
                    ["region"] = credential.Region,
                    ["provider"] = ProviderName,
                }));
                SkipRest(DnsCheckCodes.StepRecordList, DnsCheckCodes.StepTxtAdd, DnsCheckCodes.StepTxtFind, DnsCheckCodes.StepTxtDelete);
                return new DnsCheckReport(string.Empty, steps);
            }
            steps.Add(new DnsCheckStep(DnsCheckCodes.StepZoneFind, DnsCheckStatus.Passed, new Dictionary<string, string>
            {
                ["domain"] = domain,
                ["zone_name"] = zone.Name,
                ["zone_id"] = zone.Id,
            }));

            // 2. List record sets (a failure here does not block create/delete by id; keep going so one run lists every missing grant)
            try
            {
                var list = client.ListRecordSetsByZone(new ListRecordSetsByZoneRequest { ZoneId = zone.Id, Limit = 1 });
                var total = list.Metadata?.TotalCount;
                var args = new Dictionary<string, string> { ["zone_name"] = zone.Name };
                if (total.HasValue)
                    args["count"] = total.Value.ToString();
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepRecordList, DnsCheckStatus.Passed, args));
            }
            catch (Exception e)
            {
                var (_, args) = DescribeError(e, credential.Region, "dns:recordset:list");
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepRecordList, DnsCheckStatus.Failed, args));
            }

            // 3. Add a test TXT record (random name, never hits an existing record or _acme-challenge)
            var recordName = Fqdn($"_certowl-check-{Guid.NewGuid().ToString("N")[..8]}.{IssuanceService.GetBaseDomain(domain)}");
            var value = $"certowl-check-{DateTime.UtcNow:yyyyMMddHHmmss}";
            string? recordId;
            try
            {
                recordId = CreateTxt(client, zone.Id, recordName, new List<string> { value }, "CertOwl permission test, safe to delete");
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtAdd, DnsCheckStatus.Passed, new Dictionary<string, string>
                {
                    ["record"] = recordName,
                    ["value"] = value,
                }));
            }
            catch (Exception e)
            {
                var (_, args) = DescribeError(e, credential.Region, "dns:recordset:create");
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtAdd, DnsCheckStatus.Failed, args));
                SkipRest(DnsCheckCodes.StepTxtFind, DnsCheckCodes.StepTxtDelete);
                return new DnsCheckReport(string.Empty, steps);
            }

            // 4. Confirm the record exists using the same lookup as issuance
            try
            {
                var found = FindTxtRecordSet(client, zone.Id, recordName);
                if (found != null && (found.Records ?? new List<string>()).Any(r => r.Trim('"') == value))
                    steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtFind, DnsCheckStatus.Passed,
                        new Dictionary<string, string> { ["record"] = recordName }));
                else
                    steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtFind, DnsCheckStatus.Failed,
                        new Dictionary<string, string> { ["record"] = recordName, ["provider"] = ProviderName }));
            }
            catch (Exception e)
            {
                var (_, args) = DescribeError(e, credential.Region, "dns:recordset:list");
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtFind, DnsCheckStatus.Failed, args));
            }

            // 5. Delete the test record (only the one created here)
            try
            {
                client.DeleteRecordSet(new DeleteRecordSetRequest { ZoneId = zone.Id, RecordsetId = recordId });
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtDelete, DnsCheckStatus.Passed,
                    new Dictionary<string, string> { ["record"] = recordName }));
            }
            catch (Exception e)
            {
                var (_, args) = DescribeError(e, credential.Region, "dns:recordset:delete");
                args["record"] = recordName;
                steps.Add(new DnsCheckStep(DnsCheckCodes.StepTxtDelete, DnsCheckStatus.Failed, args));
                _logger.LogWarning("Failed to delete Huawei Cloud test TXT record {Record}; it must be removed manually", recordName);
            }
            return new DnsCheckReport(string.Empty, steps);
        }, ct);
    }

    /// <inheritdoc />
    public Task<List<DnsRecordRow>> ListRecordsAsync(string domain, string recordName, DnsAuthConfig credential, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var client = BuildClient(credential);
            var zoneId = FindZoneId(client, credential, domain);
            var rows = new List<DnsRecordRow>();
            const int pageSize = 500;
            var offset = 0;
            while (true)
            {
                // Type omitted on purpose: list every record set under the name, whatever its type
                // (rule 32 needs to see conflicting types such as CNAME).
                var resp = client.ListRecordSetsByZone(new ListRecordSetsByZoneRequest
                {
                    ZoneId = zoneId,
                    Name = Fqdn(recordName),
                    SearchMode = "equal",
                    Limit = pageSize,
                    Offset = offset,
                });
                var sets = resp.Recordsets ?? new List<ListRecordSets>();
                foreach (var set in sets.Where(s => SameName(s.Name, recordName)))
                {
                    var values = (set.Records ?? new List<string>()).Select(x => x.Trim('"')).Where(x => x.Length > 0).ToList();
                    rows.Add(new DnsRecordRow(recordName, set.Type ?? string.Empty, values, set.Id ?? string.Empty));
                }
                var total = resp.Metadata?.TotalCount ?? offset;
                offset += sets.Count;
                if (sets.Count == 0 || offset >= total)
                    break;
            }
            return rows;
        }, ct);
    }

    /// <inheritdoc />
    /// <summary>
    /// The record-set description to write: the record's own description clipped to the provider
    /// cap, or the management marker when the record carries none (rule 33).
    /// </summary>
    /// <param name="description">The record description as stored locally.</param>
    /// <returns>The description to send to the API.</returns>
    private string DescriptionFor(string? description)
        => DnsRecordDescription.Clip(description, DnsRecordDescription.CapFor(ProviderType)) ?? DefaultDescription;

    public Task CreateRecordAsync(string domain, string recordName, string type, IReadOnlyList<string> values, DnsAuthConfig credential, string? description = null, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            if (values.Count == 0)
                throw new ArgumentException("At least one record value is required.", nameof(values));
            var client = BuildClient(credential);
            var zoneId = FindZoneId(client, credential, domain);
            // Huawei Cloud models one record set with many values; IP values are written verbatim
            // (no TXT quoting here, unlike the challenge flow).
            client.CreateRecordSet(new CreateRecordSetRequest
            {
                ZoneId = zoneId,
                Body = new CreateRecordSetRequestBody
                {
                    Name = Fqdn(recordName),
                    Type = type,
                    Ttl = IpRecordTtl,
                    Records = values.ToList(),
                    Description = DescriptionFor(description),
                },
            });
            _logger.LogInformation("Huawei Cloud DDNS record created: {Record} ({Type}, {Count} values)", recordName, type, values.Count);
        }, ct);
    }

    /// <inheritdoc />
    public Task UpdateRecordAsync(string domain, string recordName, string type, string recordId, IReadOnlyList<string> values, DnsAuthConfig credential, string? description = null, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            if (values.Count == 0)
                throw new ArgumentException("At least one record value is required.", nameof(values));
            var client = BuildClient(credential);
            var zoneId = FindZoneId(client, credential, domain);
            client.UpdateRecordSet(new UpdateRecordSetRequest
            {
                ZoneId = zoneId,
                RecordsetId = recordId,
                Body = new UpdateRecordSetReq
                {
                    Name = Fqdn(recordName),
                    Type = type,
                    Ttl = IpRecordTtl,
                    Records = values.ToList(),
                    Description = DescriptionFor(description),
                },
            });
            _logger.LogInformation("Huawei Cloud DDNS record updated: {Record} ({Type}, id={RecordId})", recordName, type, recordId);
        }, ct);
    }

    /// <inheritdoc />
    public Task DeleteRecordAsync(string domain, string recordName, string recordId, DnsAuthConfig credential, CancellationToken ct = default)
    {
        return Task.Run(() =>
        {
            var client = BuildClient(credential);
            var zoneId = FindZoneId(client, credential, domain);
            client.DeleteRecordSet(new DeleteRecordSetRequest { ZoneId = zoneId, RecordsetId = recordId });
            _logger.LogInformation("Huawei Cloud DDNS record deleted: {Record} (id={RecordId})", recordName, recordId);
        }, ct);
    }

    /// <summary>Builds the DNS client. A missing region is a hard error — the reason U02-Q3 made Region a field.</summary>
    /// <param name="credential">DNS credential config (AK/SK + Region).</param>
    /// <returns>DNS client.</returns>
    public static DnsClient BuildClient(DnsAuthConfig credential)
    {
        if (string.IsNullOrWhiteSpace(credential.Region))
            throw new InvalidOperationException("Huawei Cloud DNS requires a region (Region), e.g. cn-north-4.");
        return DnsClient.NewBuilder()
            .WithCredential(new BasicCredentials(credential.AccessKeyId, credential.AccessKeySecret))
            .WithRegion(DnsRegion.ValueOf(credential.Region.Trim()))
            .WithHttpConfig(HttpConfig.GetDefaultConfig())
            .Build();
    }

    /// <summary>Builds the client and records the region step result in the report.</summary>
    private static bool TryBuildClient(DnsAuthConfig credential, List<DnsCheckStep> steps, out DnsClient client)
    {
        try
        {
            client = BuildClient(credential);
            steps.Add(new DnsCheckStep(DnsCheckCodes.StepRegion, DnsCheckStatus.Passed, new Dictionary<string, string>
            {
                ["region"] = credential.Region.Trim(),
                ["provider"] = ProviderName,
            }));
            return true;
        }
        catch (Exception e)
        {
            var (_, args) = DescribeError(e, credential.Region, null);
            steps.Add(new DnsCheckStep(DnsCheckCodes.StepRegion, DnsCheckStatus.Failed, args));
            client = null!;
            return false;
        }
    }

    /// <summary>
    /// Lists candidate zone names from a full domain upwards: a.test.example.com → a.test.example.com, test.example.com, example.com.
    /// The * prefix and trailing dot are removed; at least two labels are kept.
    /// </summary>
    /// <param name="domain">Domain.</param>
    /// <returns>Candidate zone names (no trailing dot), longest first.</returns>
    public static List<string> ZoneCandidates(string domain)
    {
        var labels = IssuanceService.GetBaseDomain(domain.Trim()).TrimEnd('.').Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length <= 2)
            return new List<string> { string.Join('.', labels) };
        return Enumerable.Range(0, labels.Length - 1).Select(i => string.Join('.', labels[i..])).ToList();
    }

    /// <summary>Walks labels upwards to find the zone; returns the zone (null when not found) and the candidates tried.</summary>
    /// <param name="client">DNS client.</param>
    /// <param name="domain">Domain (may be a subdomain).</param>
    /// <returns>The zone and the candidate names tried.</returns>
    public static (PublicZoneResp? Zone, List<string> Tried) FindZone(DnsClient client, string domain)
    {
        var tried = new List<string>();
        foreach (var candidate in ZoneCandidates(domain))
        {
            tried.Add(candidate);
            var resp = client.ListPublicZones(new ListPublicZonesRequest { Name = Fqdn(candidate), SearchMode = "equal" });
            var zone = resp.Zones?.FirstOrDefault(z => SameName(z.Name, candidate));
            if (zone?.Id != null)
                return (zone, tried);
        }
        return (null, tried);
    }

    /// <summary>Walks labels upwards to find the zone id (test.example.com belongs to zone example.com.).</summary>
    /// <param name="client">DNS client.</param>
    /// <param name="credential">Credential (region is only used for the error message).</param>
    /// <param name="domain">Base domain.</param>
    /// <returns>Zone id.</returns>
    public static string FindZoneId(DnsClient client, DnsAuthConfig credential, string domain)
    {
        var (zone, tried) = FindZone(client, domain);
        if (zone == null)
            throw new InvalidOperationException($"No zone found under Huawei Cloud region {credential.Region}: tried {string.Join(", ", tried)} (check the region setting and zone ownership)");
        return zone.Id;
    }

    /// <summary>Finds the same-name TXT record set, or null. Record names are compared as full domains, ignoring the trailing dot and case.</summary>
    /// <param name="client">DNS client.</param>
    /// <param name="zoneId">Zone id.</param>
    /// <param name="recordName">Record name.</param>
    /// <returns>The record set or null.</returns>
    public static ListRecordSets? FindTxtRecordSet(DnsClient client, string zoneId, string recordName)
    {
        var resp = client.ListRecordSetsByZone(new ListRecordSetsByZoneRequest
        {
            ZoneId = zoneId,
            Name = Fqdn(recordName),
            Type = "TXT",
            SearchMode = "equal",
        });
        return resp.Recordsets?.FirstOrDefault(r => SameName(r.Name, recordName));
    }

    /// <summary>Normalizes to a fully qualified name with trailing dot (Huawei Cloud's format).</summary>
    /// <param name="name">Domain or record name.</param>
    /// <returns>e.g. _acme-challenge.example.com.</returns>
    public static string Fqdn(string name) => name.Trim().TrimEnd('.') + ".";

    /// <summary>Compares two domain names, ignoring case and the trailing dot.</summary>
    /// <param name="a">Name a.</param>
    /// <param name="b">Name b.</param>
    /// <returns>True when equal.</returns>
    public static bool SameName(string? a, string? b) =>
        a != null && b != null && string.Equals(a.Trim().TrimEnd('.'), b.Trim().TrimEnd('.'), StringComparison.OrdinalIgnoreCase);

    /// <summary>Quotes a TXT value (Huawei Cloud requires quoted TXT values; existing quotes are stripped first).</summary>
    /// <param name="value">TXT value.</param>
    /// <returns>The quoted value.</returns>
    public static string QuoteTxt(string value) => $"\"{value.Trim('"')}\"";

    /// <summary>Merges a new value into the existing record values (returned values may be quoted; strip and re-add, idempotent).</summary>
    /// <param name="current">Existing values (may be null).</param>
    /// <param name="value">Value to add.</param>
    /// <returns>Merged list (unquoted).</returns>
    public static List<string> MergeValue(IEnumerable<string>? current, string value)
    {
        var list = (current ?? Array.Empty<string>()).Select(x => x.Trim('"')).Where(x => !string.IsNullOrEmpty(x)).Distinct().ToList();
        if (!list.Contains(value))
            list.Add(value);
        return list;
    }

    /// <summary>Drops a value from the record value list.</summary>
    /// <param name="current">Existing values.</param>
    /// <param name="value">Value to drop.</param>
    /// <returns>Remaining values (unquoted).</returns>
    public static List<string> RemoveValue(IEnumerable<string>? current, string value)
    {
        return (current ?? Array.Empty<string>()).Select(x => x.Trim('"')).Where(x => x != value && !string.IsNullOrEmpty(x)).ToList();
    }

    /// <summary>Creates a TXT record set and returns its id.</summary>
    private static string CreateTxt(DnsClient client, string zoneId, string recordName, List<string> values, string description)
    {
        var resp = client.CreateRecordSet(new CreateRecordSetRequest
        {
            ZoneId = zoneId,
            Body = new CreateRecordSetRequestBody
            {
                Name = Fqdn(recordName),
                Type = "TXT",
                Ttl = TxtTtl,
                Records = values.Select(QuoteTxt).ToList(),
                Description = description,
            },
        });
        return resp.Id;
    }

    /// <summary>Overwrites the values of a TXT record set.</summary>
    private static void UpdateTxt(DnsClient client, string zoneId, string recordsetId, string recordName, int ttl, List<string> values)
    {
        client.UpdateRecordSet(new UpdateRecordSetRequest
        {
            ZoneId = zoneId,
            RecordsetId = recordsetId,
            Body = new UpdateRecordSetReq { Name = Fqdn(recordName), Type = "TXT", Ttl = ttl, Records = values.Select(QuoteTxt).ToList() },
        });
    }

    /// <summary>
    /// Translates a Huawei Cloud SDK exception into an error code plus args for the UI.
    /// The 403 branch parses the denied action (e.g. dns:zone:list) out of the message; signature, AK, region and
    /// network errors map to their own codes. All wording lives in the UI message table.
    /// </summary>
    /// <param name="e">Exception.</param>
    /// <param name="region">Region (used for the network hint endpoints).</param>
    /// <param name="expectedAction">The grant this step needs; used when the 403 message carries no action.</param>
    /// <returns>Error code and args (the args also carry <c>error_code</c> so they can be merged into a failed step directly).</returns>
    public static (string Code, Dictionary<string, string> Args) DescribeError(Exception e, string? region, string? expectedAction, string? netEndpoints = null)
    {
        region = region?.Trim();
        switch (e)
        {
            case ServiceResponseException s when s.HttpStatusCode == 403:
                {
                    var args = CommonArgs(DnsCheckCodes.ErrHttpForbidden);
                    args["http_status"] = s.HttpStatusCode.ToString();
                    args["provider_error_code"] = s.ErrorCode ?? string.Empty;
                    args["error_detail"] = Clip(s.ErrorMsg ?? s.Message);
                    var m = DeniedAction.Match(s.ErrorMsg ?? s.Message ?? string.Empty);
                    var action = m.Success ? m.Groups["action"].Value : expectedAction;
                    if (action != null)
                        args["action"] = action;
                    if (m.Success && m.Groups["resource"].Value.EndsWith(":zone:*", StringComparison.Ordinal))
                        args["scope_all"] = "true";
                    return (DnsCheckCodes.ErrHttpForbidden, args);
                }
            case ServiceResponseException s when s.HttpStatusCode == 401:
                {
                    var args = CommonArgs(DnsCheckCodes.ErrHttpUnauthorized);
                    args["http_status"] = s.HttpStatusCode.ToString();
                    args["provider_error_code"] = s.ErrorCode ?? string.Empty;
                    args["error_detail"] = Clip(s.ErrorMsg ?? s.Message);
                    args["cause"] = AuthCause(s.ErrorMsg ?? s.Message);
                    return (DnsCheckCodes.ErrHttpUnauthorized, args);
                }
            case ServiceResponseException s:
                {
                    var args = CommonArgs(DnsCheckCodes.ErrHttp);
                    args["http_status"] = s.HttpStatusCode.ToString();
                    args["provider_error_code"] = s.ErrorCode ?? string.Empty;
                    args["error_detail"] = Clip(s.ErrorMsg ?? s.Message);
                    return (DnsCheckCodes.ErrHttp, args);
                }
            case RequestTimeoutException or ConnectionException or HttpRequestException or TaskCanceledException:
                {
                    var args = CommonArgs(DnsCheckCodes.ErrNetwork);
                    args["error_type"] = e.GetType().Name;
                    args["error_detail"] = Clip(e.Message);
                    // which hosts to open in the server's egress firewall; callers pass the endpoints they actually call
                    args["endpoints"] = netEndpoints ?? $"dns.{region}.myhuaweicloud.com, iam.{region}.myhuaweicloud.com";
                    return (DnsCheckCodes.ErrNetwork, args);
                }
            case SdkException when e.Message.Contains("Incorrect IAM authentication information", StringComparison.OrdinalIgnoreCase)
                                   || e.Message.Contains("Unauthorized", StringComparison.OrdinalIgnoreCase):
                {
                    var args = CommonArgs(DnsCheckCodes.ErrCredential);
                    args["error_detail"] = Clip(e.Message);
                    args["cause"] = AuthCause(e.Message);
                    return (DnsCheckCodes.ErrCredential, args);
                }
            case ArgumentException when e.Message.Contains("region", StringComparison.OrdinalIgnoreCase):
                {
                    var args = CommonArgs(DnsCheckCodes.ErrRegionUnsupported);
                    args["region"] = region ?? string.Empty;
                    return (DnsCheckCodes.ErrRegionUnsupported, args);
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

    private static string AuthCause(string? message) =>
        message != null && message.Contains("signature failed", StringComparison.OrdinalIgnoreCase) ? "sk" : "ak";

    // Cut off the canonical request and cap the length, so no full request ends up in the UI or logs
    private static string Clip(string? message)
    {
        var text = (message ?? string.Empty).Trim();
        var cut = text.IndexOf("canonical_request", StringComparison.OrdinalIgnoreCase);
        if (cut >= 0)
            text = text[..cut].TrimEnd(' ', ',', ':', ';');
        return text.Length > 300 ? text[..300] + "…" : text;
    }
}
