using CertOwl.Core.Models;

namespace CertOwl.Core.Abstractions;

/// <summary>
/// Generic DNS record operations (list/create/update/delete of any record type) for the DDNS
/// update flow, one implementation per cloud vendor. Kept separate from <see cref="IDnsProvider"/>,
/// which only knows TXT challenge rows: the DDNS flow must inspect and replace A/AAAA records and
/// must see conflicting record types (rule 32), while the issuance flow keeps its narrow interface.
/// All methods throw on provider failures; the caller translates exceptions into failed results.
/// </summary>
public interface IDnsRecordOperator : IProviderComponent
{
    /// <summary>The DnsAuthConfig.ProviderType value this implementation corresponds to, e.g. huaweicloud.</summary>
    string ProviderType { get; }

    /// <summary>
    /// Lists every record row under one full record name, across all record types, so the caller
    /// can apply the adaptive update rules (rule 32): nothing there → create; only the target
    /// type → update; other types → conflict.
    /// </summary>
    /// <param name="domain">The record's domain (may be a subdomain; the zone is located from it).</param>
    /// <param name="recordName">The full record name, e.g. ddns.example.com.</param>
    /// <param name="credential">The DNS credential config used for the API calls.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>The rows under the record name (empty when the name carries no record).</returns>
    Task<List<DnsRecordRow>> ListRecordsAsync(string domain, string recordName, DnsAuthConfig credential, CancellationToken ct = default);

    /// <summary>
    /// Creates a record of the given type under the record name. Huawei Cloud creates one record
    /// set carrying all values; Alibaba Cloud and Tencent Cloud store one row per value, so one
    /// row is created per value.
    /// </summary>
    /// <param name="domain">The record's domain (may be a subdomain; the zone is located from it).</param>
    /// <param name="recordName">The full record name, e.g. ddns.example.com.</param>
    /// <param name="type">The record type, A or AAAA in the DDNS flow.</param>
    /// <param name="values">The record values to create.</param>
    /// <param name="credential">The DNS credential config used for the API calls.</param>
    /// <param name="ct">Cancellation token.</param>
    Task CreateRecordAsync(string domain, string recordName, string type, IReadOnlyList<string> values, DnsAuthConfig credential, string? description = null, CancellationToken ct = default);

    /// <summary>
    /// Updates one existing record row addressed by its provider-side id. Huawei Cloud replaces
    /// the whole value list of the record set; Alibaba Cloud and Tencent Cloud rows carry one
    /// value, so exactly one value must be given (the caller deletes the rows it does not need).
    /// </summary>
    /// <param name="domain">The record's domain (may be a subdomain; the zone is located from it).</param>
    /// <param name="recordName">The full record name, e.g. ddns.example.com.</param>
    /// <param name="type">The record type; sent unchanged, the APIs require it.</param>
    /// <param name="recordId">The row id as returned by <see cref="ListRecordsAsync"/>.</param>
    /// <param name="values">The new record values; exactly one on Alibaba Cloud and Tencent Cloud.</param>
    /// <param name="credential">The DNS credential config used for the API calls.</param>
    /// <param name="ct">Cancellation token.</param>
    Task UpdateRecordAsync(string domain, string recordName, string type, string recordId, IReadOnlyList<string> values, DnsAuthConfig credential, string? description = null, CancellationToken ct = default);

    /// <summary>
    /// Deletes one existing record row addressed by its provider-side id. On Alibaba Cloud the
    /// record disappears with its last row; on Tencent Cloud and Huawei Cloud the row deletion
    /// removes the record itself.
    /// </summary>
    /// <param name="domain">The record's domain (may be a subdomain; the zone is located from it).</param>
    /// <param name="recordName">The full record name, e.g. ddns.example.com.</param>
    /// <param name="recordId">The row id as returned by <see cref="ListRecordsAsync"/>.</param>
    /// <param name="credential">The DNS credential config used for the API calls.</param>
    /// <param name="ct">Cancellation token.</param>
    Task DeleteRecordAsync(string domain, string recordName, string recordId, DnsAuthConfig credential, CancellationToken ct = default);
}
