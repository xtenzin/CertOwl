namespace CertOwl.Services;

/// <summary>Data masking utility class.</summary>
public static class DataMask
{
    /// <summary>Masks an AccessKey ID: keeps the first 4 and last 4 characters, middle replaced by ****.</summary>
    /// <param name="akId">Raw AccessKey ID; returns "****" when null or whitespace.</param>
    /// <returns>The masked string.</returns>
    /// <summary>Masks an AccessKey Secret: same rule as MaskAccessKey.</summary>
    public static string MaskSecret(string? secret)
    {
        if (string.IsNullOrWhiteSpace(secret) || secret.Length <= 8)
            return "****";
        return secret[..4] + "****" + secret[^4..];
    }

    public static string MaskAccessKey(string? akId)
    {
        if (string.IsNullOrWhiteSpace(akId) || akId.Length <= 8)
            return "****";
        return akId[..4] + "****" + akId[^4..];
    }

    /// <summary>Masks an API KEY: keeps the first 3 and last 3 characters, middle is a fixed ***.
    /// Used in activity logs: admins can spot bogus keys by their head and tail yet cannot reconstruct the original.
    /// Under 7 characters the kept segments would cover almost the whole key, so it is hidden entirely as ***.</summary>
    /// <param name="apiKey">Raw key carried by the request; null or whitespace returns null (none carried, nothing shown).</param>
    public static string? MaskApiKey(string? apiKey)
    {
        if (string.IsNullOrWhiteSpace(apiKey))
            return null;
        var key = apiKey.Trim();
        if (key.Length <= 6)
            return "***";
        return key[..3] + "***" + key[^3..];
    }
}
