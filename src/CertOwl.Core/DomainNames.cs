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
}
