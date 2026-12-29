using System.Text.Json.Serialization;

namespace CertOwl.Core.Models;

/// <summary>Address family of a public IP source (ML03-004). Wire names follow the P2-04 enum table; each source supports exactly one family.</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum AddressFamily
{
    /// <summary>IPv4; DDNS records use A records.</summary>
    [JsonStringEnumMemberName("IPV4")]
    Ipv4,

    /// <summary>IPv6; DDNS records use AAAA records.</summary>
    [JsonStringEnumMemberName("IPV6")]
    Ipv6
}

/// <summary>Built-in parse rule of a public IP source (ML03-005). Rules are built in; user-defined regexes are not accepted (rule 21).</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum IpParseRule
{
    /// <summary>The response body is the IP itself.</summary>
    [JsonStringEnumMemberName("PLAIN_IP")]
    PlainIp,

    /// <summary>Extract the first valid IP from text; IPv4 preferred; an IPv4-mapped IPv6 prefix is stripped (rule 21).</summary>
    [JsonStringEnumMemberName("SMART_EXTRACT")]
    SmartExtract
}

/// <summary>Result of one DDNS update run (ML03-006).</summary>
[JsonConverter(typeof(JsonStringEnumConverter))]
public enum DdnsUpdateResult
{
    /// <summary>The update succeeded (or the IP did not change, so no cloud call was needed).</summary>
    [JsonStringEnumMemberName("SUCCESS")]
    Success,

    /// <summary>The update failed; the reason travels with the result.</summary>
    [JsonStringEnumMemberName("FAILED")]
    Failed
}

/// <summary>Maps DDNS enums to the lowercase values stored in the database (P2-03 TB01-005/TB01-006); the wire keeps the uppercase names of the P2-04 enum tables.</summary>
public static class DdnsEnumMap
{
    /// <summary>Maps a parse rule to its database value.</summary>
    public static string ParseRuleToDb(IpParseRule rule) => rule == IpParseRule.PlainIp ? "plain_ip" : "smart_extract";

    /// <summary>Reads a parse rule from its database value; false for unknown values.</summary>
    public static bool TryParseRuleFromDb(string? value, out IpParseRule rule)
    {
        switch (value)
        {
            case "plain_ip": rule = IpParseRule.PlainIp; return true;
            case "smart_extract": rule = IpParseRule.SmartExtract; return true;
            default: rule = default; return false;
        }
    }

    /// <summary>Maps an address family to its wire name (the P2-04 enum table value, e.g. IPV4).</summary>
    public static string FamilyToWire(AddressFamily family) => family == AddressFamily.Ipv4 ? "IPV4" : "IPV6";

    /// <summary>Maps an address family to its database value.</summary>
    public static string FamilyToDb(AddressFamily family) => family == AddressFamily.Ipv4 ? "ipv4" : "ipv6";

    /// <summary>Reads an address family from its database value; false for unknown values.</summary>
    public static bool TryFamilyFromDb(string? value, out AddressFamily family)
    {
        switch (value)
        {
            case "ipv4": family = AddressFamily.Ipv4; return true;
            case "ipv6": family = AddressFamily.Ipv6; return true;
            default: family = default; return false;
        }
    }

    /// <summary>Maps an update result to its database value.</summary>
    public static string ResultToDb(DdnsUpdateResult result) => result == DdnsUpdateResult.Success ? "SUCCESS" : "FAILED";

    /// <summary>Reads an update result from its database value; false for empty or unknown values (never updated).</summary>
    public static bool TryResultFromDb(string? value, out DdnsUpdateResult result)
    {
        switch (value)
        {
            case "SUCCESS": result = DdnsUpdateResult.Success; return true;
            case "FAILED": result = DdnsUpdateResult.Failed; return true;
            default: result = default; return false;
        }
    }
}
