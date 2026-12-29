namespace CertOwl.Core.Models;

/// <summary>
/// One DNS record row as the DDNS update flow sees it: the record name, its type, its values and
/// the provider-side id needed to update or delete it. Huawei Cloud models a record set as one
/// row with many values; Alibaba Cloud and Tencent Cloud model one row per value, in which case
/// each row carries a single value and its own id.
/// </summary>
/// <param name="Name">The full record name, e.g. ddns.example.com.</param>
/// <param name="Type">The record type as stored by the provider (A, AAAA, CNAME, ...).</param>
/// <param name="Values">The record values; one entry per row on Alibaba Cloud and Tencent Cloud.</param>
/// <param name="Id">The provider-side record (or record set) id.</param>
public record DnsRecordRow(string Name, string Type, IReadOnlyList<string> Values, string Id);
