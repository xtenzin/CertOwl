using CertOwl.Services;
using Xunit;

namespace CertOwl.Tests;

/// <summary>Unit tests for DataMask.MaskAccessKey.</summary>
public class DataMaskTests
{
    // D1: 20-char AK → first 4 + **** + last 4
    [Fact]
    public void MaskAccessKey_20Chars_ReturnsMasked()
    {
        var result = DataMask.MaskAccessKey("HPUAXXXX2012345678TM");
        Assert.Equal("HPUA****78TM", result);
    }

    // D2: length 8 → ****
    [Fact]
    public void MaskAccessKey_Length8_ReturnsAllMasked()
    {
        var result = DataMask.MaskAccessKey("12345678");
        Assert.Equal("****", result);
    }

    // D3: null / blank → ****
    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MaskAccessKey_NullOrBlank_ReturnsAllMasked(string? input)
    {
        var result = DataMask.MaskAccessKey(input);
        Assert.Equal("****", result);
    }

    // API KEY masking: first 3 + *** + last 3; absent input yields null; too short (head+tail would reassemble the original) keeps only ***
    [Theory]
    [InlineData("certowl-dev-key", "cer***key")]
    [InlineData("abcdefgh", "abc***fgh")]      // exactly 8 chars, middle 2 still masked
    [InlineData("abcdef", "***")]              // 6 chars: first 3 + last 3 = the whole text, must be fully hidden
    [InlineData("short", "***")]
    [InlineData("  spaced-key-999  ", "spa***999")] // Trim first, then mask
    public void MaskApiKey_KeepsThreeHeadThreeTail(string? input, string expected)
    {
        Assert.Equal(expected, DataMask.MaskApiKey(input));
    }

    [Theory]
    [InlineData(null)]
    [InlineData("")]
    [InlineData("   ")]
    public void MaskApiKey_NullOrBlank_ReturnsNull(string? input)
    {
        Assert.Null(DataMask.MaskApiKey(input));
    }
}
