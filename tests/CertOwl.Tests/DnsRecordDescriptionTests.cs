using CertOwl.Services;
using Xunit;

namespace CertOwl.Tests;

// Rule 33: per-provider description caps and clipping behaviour.
public class DnsRecordDescriptionTests
{
    [Fact]
    public void CapFor_KnownProviders_ReturnsTheUnifiedCap()
    {
        Assert.Equal(48, DnsRecordDescription.CapFor("huaweicloud"));
        Assert.Equal(48, DnsRecordDescription.CapFor("tencentcloud"));
    }

    [Fact]
    public void CapFor_ProviderWithoutDescriptionField_ReturnsNull()
    {
        Assert.Null(DnsRecordDescription.CapFor("aliyun"));
        Assert.Null(DnsRecordDescription.CapFor(null));
    }

    [Fact]
    public void Clip_TruncatesToTheProviderCap()
    {
        var clipped = DnsRecordDescription.Clip(new string('D', 300), DnsRecordDescription.CapFor("huaweicloud"));
        Assert.Equal(new string('D', 48), clipped);
    }

    [Fact]
    public void Clip_KeepsShortTextAndTrims()
    {
        Assert.Equal("home edge", DnsRecordDescription.Clip("  home edge  ", 48));
    }

    [Fact]
    public void Clip_EmptyOrWhitespace_StaysNull()
    {
        Assert.Null(DnsRecordDescription.Clip(null, 48));
        Assert.Null(DnsRecordDescription.Clip("", 48));
        Assert.Null(DnsRecordDescription.Clip("   ", 48));
    }

    [Fact]
    public void The_Limits_ArePinned()
    {
        Assert.Equal(512, DnsRecordDescription.LocalLimit);
        Assert.Equal(48, DnsRecordDescription.CloudLimit);
    }
}
