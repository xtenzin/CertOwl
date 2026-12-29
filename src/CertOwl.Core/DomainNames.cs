namespace CertOwl.Core;

/// <summary>Domain-name helpers shared across layers.</summary>
public static class DomainNames
{
    /// <summary>Extracts the base domain: strips the * prefix, otherwise returns the original value.</summary>
    /// <param name="domain">Domain name (may be in wildcard form).</param>
    /// <returns>The base domain.</returns>
    public static string GetBaseDomain(string domain)
    {
        if (domain.StartsWith("*."))
            return domain.Substring(2);
        return domain;
    }

    /// <summary>
    /// Lists candidate zone names from a full domain upwards: a.test.example.com → a.test.example.com, test.example.com, example.com.
    /// The * prefix and trailing dot are removed; at least two labels are kept.
    /// </summary>
    /// <param name="domain">Domain.</param>
    /// <returns>Candidate zone names (no trailing dot), longest first.</returns>
    public static List<string> ZoneCandidates(string domain)
    {
        var labels = GetBaseDomain(domain.Trim()).TrimEnd('.').Split('.', StringSplitOptions.RemoveEmptyEntries);
        if (labels.Length <= 2)
            return new List<string> { string.Join('.', labels) };
        return Enumerable.Range(0, labels.Length - 1).Select(i => string.Join('.', labels[i..])).ToList();
    }

    /// <summary>Compares two domain names, ignoring case and the trailing dot.</summary>
    /// <param name="a">Name a.</param>
    /// <param name="b">Name b.</param>
    /// <returns>True when equal.</returns>
    public static bool SameName(string? a, string? b) =>
        a != null && b != null && string.Equals(a.Trim().TrimEnd('.'), b.Trim().TrimEnd('.'), StringComparison.OrdinalIgnoreCase);

    /// <summary>RR prefix of a record name inside a zone: _acme-challenge.example.com in example.com → _acme-challenge; the apex itself → @.</summary>
    /// <param name="recordName">Full record name.</param>
    /// <param name="zone">Zone (root domain).</param>
    /// <returns>The record-name prefix inside the zone.</returns>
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
}
