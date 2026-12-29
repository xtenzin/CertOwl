using System.Text.Json;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using CertOwl.Services;
using Xunit;

namespace CertOwl.Tests;

/// <summary>A fetcher that answers from a preset result; no network is involved.</summary>
internal sealed class FakeIpFetcher : IIpFetcher
{
    /// <summary>The result every fetch returns.</summary>
    public IpFetchResult Result { get; set; } = IpFetchResult.Success("1.2.3.4");

    /// <summary>The provider of the last fetch.</summary>
    public string? LastProvider { get; private set; }

    /// <summary>The url of the last fetch.</summary>
    public string? LastUrl { get; private set; }

    /// <inheritdoc />
    public Task<IpFetchResult> FetchAsync(string provider, string url, CancellationToken ct = default)
    {
        LastProvider = provider;
        LastUrl = url;
        return Task.FromResult(Result);
    }
}

/// <summary>Parse-rule behaviour of public IP sources (rules 21, 24): plain IP bodies, smart extraction, IPv4-mapped prefix normalization.</summary>
public class IpParserTests
{
    [Theory]
    [InlineData("192.168.1.1", "192.168.1.1", AddressFamily.Ipv4)]
    [InlineData("  8.8.8.8  ", "8.8.8.8", AddressFamily.Ipv4)]
    [InlineData("2001:db8::1", "2001:db8::1", AddressFamily.Ipv6)]
    [InlineData("::ffff:1.2.3.4", "1.2.3.4", AddressFamily.Ipv4)]
    public void PlainIp_ValidBodies(string raw, string expectedIp, AddressFamily expectedFamily)
    {
        var result = IpParser.Parse(IpParseRule.PlainIp, raw);
        Assert.True(result.Ok);
        Assert.Equal(expectedIp, result.Ip);
        Assert.Equal(expectedFamily, result.Family);
        Assert.Null(result.Error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("   ")]
    [InlineData("hello")]
    [InlineData("123")]
    [InlineData("999.1.1.1")]
    [InlineData("\"1.2.3.4\"")]
    [InlineData("1.2.3.4, 5.6.7.8")] // a list is not the IP itself
    public void PlainIp_InvalidBodies_Fail(string raw)
    {
        var result = IpParser.Parse(IpParseRule.PlainIp, raw);
        Assert.False(result.Ok);
        Assert.Null(result.Ip);
        Assert.NotNull(result.Error);
    }

    [Theory]
    [InlineData("1.2.3.4", "1.2.3.4")]
    [InlineData("Your public IP: 8.8.8.8\r\n", "8.8.8.8")]
    [InlineData("::ffff:171.213.1.100", "171.213.1.100")]
    [InlineData("v999.1.1.1 real 10.0.0.1", "10.0.0.1")]
    [InlineData("2001:db8::1 and 8.8.8.8", "8.8.8.8")]
    [InlineData("1.2.3.4, 5.6.7.8, 9.10.11.12", "1.2.3.4")] // comma-separated list: the first IP wins
    public void SmartExtract_Ipv4Found(string raw, string expectedIp)
    {
        var result = IpParser.Parse(IpParseRule.SmartExtract, raw);
        Assert.True(result.Ok);
        Assert.Equal(expectedIp, result.Ip);
        Assert.Equal(AddressFamily.Ipv4, result.Family);
    }

    [Theory]
    [InlineData("2001:db8::1")]
    [InlineData("addr=2001:db8::1; ok")]
    [InlineData("::1")]
    public void SmartExtract_Ipv6Found(string raw)
    {
        var result = IpParser.Parse(IpParseRule.SmartExtract, raw);
        Assert.True(result.Ok);
        Assert.Equal(AddressFamily.Ipv6, result.Family);
        Assert.NotNull(result.Ip);
    }

    [Theory]
    [InlineData("")]
    [InlineData("no ip here")]
    [InlineData("version 1.2")]
    public void SmartExtract_NothingValid_Fails(string raw)
    {
        var result = IpParser.Parse(IpParseRule.SmartExtract, raw);
        Assert.False(result.Ok);
        Assert.Null(result.Ip);
        Assert.NotNull(result.Error);
    }
}

/// <summary>Fetch-and-parse orchestration of <see cref="IpSourceService"/> and the url fetcher's own guards.</summary>
public class IpSourceServiceTests
{
    private static PublicIpSource Source(string parseRule = "plain_ip", string provider = "url", string url = "https://example.invalid/ip") => new()
    {
        Name = "test-source",
        Provider = provider,
        ParseRule = parseRule,
        Url = url,
        AddressFamily = "ipv4"
    };

    [Fact]
    public async Task TestAsync_Ok_ReturnsRawIpAndFamily()
    {
        var fetcher = new FakeIpFetcher { Result = IpFetchResult.Success("8.8.8.8\n") };
        var service = new IpSourceService(fetcher, new DdnsServiceTests.FakeIpSourceSnapshotStore());
        var outcome = await service.TestAsync("url", IpParseRule.PlainIp, "https://example.invalid/ip");
        Assert.True(outcome.ErrorMessage is null);
        Assert.Equal("8.8.8.8\n", outcome.RawResponse);
        Assert.Equal("8.8.8.8", outcome.Ip);
        Assert.Equal(AddressFamily.Ipv4, outcome.AddressFamily);
        Assert.Equal("url", fetcher.LastProvider);
    }

    [Fact]
    public async Task TestAsync_FetchFails_CarriesErrorAndKeepsRaw()
    {
        var fetcher = new FakeIpFetcher { Result = IpFetchResult.Failure("partial", "HTTP 500") };
        var service = new IpSourceService(fetcher, new DdnsServiceTests.FakeIpSourceSnapshotStore());
        var outcome = await service.TestAsync("url", IpParseRule.PlainIp, "https://example.invalid/ip");
        Assert.NotNull(outcome.ErrorMessage);
        Assert.Contains("HTTP 500", outcome.ErrorMessage);
        Assert.Equal("partial", outcome.RawResponse);
        Assert.Null(outcome.Ip);
    }

    [Fact]
    public async Task TestAsync_ParseFails_KeepsRawBody()
    {
        var fetcher = new FakeIpFetcher { Result = IpFetchResult.Success("not an ip") };
        var service = new IpSourceService(fetcher, new DdnsServiceTests.FakeIpSourceSnapshotStore());
        var outcome = await service.TestAsync("url", IpParseRule.PlainIp, "https://example.invalid/ip");
        Assert.NotNull(outcome.ErrorMessage);
        Assert.Equal("not an ip", outcome.RawResponse);
        Assert.Null(outcome.Ip);
    }

    [Fact]
    public async Task FetchCurrentAsync_Ok_UsesStoredRule()
    {
        var fetcher = new FakeIpFetcher { Result = IpFetchResult.Success("1.2.3.4") };
        var service = new IpSourceService(fetcher, new DdnsServiceTests.FakeIpSourceSnapshotStore());
        var outcome = await service.FetchCurrentAsync(Source("smart_extract"), bypassCache: false);
        Assert.True(outcome.ErrorMessage is null);
        Assert.Equal("1.2.3.4", outcome.Ip);
    }

    [Fact]
    public async Task FetchCurrentAsync_UnknownRule_Fails()
    {
        var service = new IpSourceService(new FakeIpFetcher(), new DdnsServiceTests.FakeIpSourceSnapshotStore());
        var outcome = await service.FetchCurrentAsync(Source("weird_rule"), bypassCache: false);
        Assert.NotNull(outcome.ErrorMessage);
        Assert.Contains("unknown parse rule", outcome.ErrorMessage);
    }

    [Fact]
    public async Task UrlIpFetcher_UnsupportedProvider_Fails()
    {
        var fetcher = new UrlIpFetcher();
        var result = await fetcher.FetchAsync("ftp", "https://example.invalid/ip");
        Assert.False(result.Ok);
        Assert.Contains("has no implementation", result.Error);
    }

    [Theory]
    [InlineData("")]
    [InlineData("not a url")]
    [InlineData("ftp://example.invalid/ip")]
    public async Task UrlIpFetcher_BadUrl_Fails(string url)
    {
        var fetcher = new UrlIpFetcher();
        var result = await fetcher.FetchAsync("url", url);
        Assert.False(result.Ok);
        Assert.NotNull(result.Error);
    }
}

/// <summary>The wire contract of the DDNS enums: uppercase names on the wire, lowercase values in the database.</summary>
public class DdnsEnumTests
{
    [Theory]
    [InlineData(AddressFamily.Ipv4, "IPV4")]
    [InlineData(AddressFamily.Ipv6, "IPV6")]
    public void AddressFamily_WireNames(AddressFamily value, string wire)
    {
        Assert.Equal(JsonSerializer.Serialize(value), $"\"{wire}\"");
        Assert.Equal(value, JsonSerializer.Deserialize<AddressFamily>($"\"{wire}\""));
    }

    [Theory]
    [InlineData(IpParseRule.PlainIp, "PLAIN_IP")]
    [InlineData(IpParseRule.SmartExtract, "SMART_EXTRACT")]
    public void IpParseRule_WireNames(IpParseRule value, string wire)
    {
        Assert.Equal(JsonSerializer.Serialize(value), $"\"{wire}\"");
        Assert.Equal(value, JsonSerializer.Deserialize<IpParseRule>($"\"{wire}\""));
    }

    [Theory]
    [InlineData(DdnsUpdateResult.Success, "SUCCESS")]
    [InlineData(DdnsUpdateResult.Failed, "FAILED")]
    public void DdnsUpdateResult_WireNames(DdnsUpdateResult value, string wire)
    {
        Assert.Equal(JsonSerializer.Serialize(value), $"\"{wire}\"");
        Assert.Equal(value, JsonSerializer.Deserialize<DdnsUpdateResult>($"\"{wire}\""));
    }

    [Fact]
    public void EnumMap_RoundTrips()
    {
        Assert.Equal("plain_ip", DdnsEnumMap.ParseRuleToDb(IpParseRule.PlainIp));
        Assert.True(DdnsEnumMap.TryParseRuleFromDb("smart_extract", out var rule));
        Assert.Equal(IpParseRule.SmartExtract, rule);
        Assert.False(DdnsEnumMap.TryParseRuleFromDb("weird", out _));
        Assert.Equal("ipv6", DdnsEnumMap.FamilyToDb(AddressFamily.Ipv6));
        Assert.True(DdnsEnumMap.TryFamilyFromDb("ipv4", out var family));
        Assert.Equal(AddressFamily.Ipv4, family);
        Assert.False(DdnsEnumMap.TryFamilyFromDb("", out _));
        Assert.Equal("SUCCESS", DdnsEnumMap.ResultToDb(DdnsUpdateResult.Success));
        Assert.True(DdnsEnumMap.TryResultFromDb("FAILED", out var result));
        Assert.Equal(DdnsUpdateResult.Failed, result);
        Assert.False(DdnsEnumMap.TryResultFromDb("", out _));
    }
}
