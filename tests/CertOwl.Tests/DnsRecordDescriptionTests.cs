using CertOwl.Core;
using Xunit;

namespace CertOwl.Tests;

// Rule 33: the uniform description cap and clipping behaviour (per-vendor caps now live in the platform libraries).
public class DnsRecordDescriptionTests
{
    [Fact]
    public void Clip_TruncatesToTheCloudLimit()
    {
        var clipped = DnsRecordDescription.Clip(new string('D', 300), DnsRecordDescription.CloudLimit);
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
