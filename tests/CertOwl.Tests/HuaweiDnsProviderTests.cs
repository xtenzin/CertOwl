using CertOwl.CloudPlatforms.HuaweiCloud;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using CertOwl.Services;
using HuaweiCloud.SDK.Dns.V2;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace CertOwl.Tests;

public class HuaweiDnsProviderTests
{
    // H1: MergeValue(null, "v1") returns ["v1"]
    [Fact]
    public void H1_MergeValue_Null_Current_ReturnsSingleValue()
    {
        var result = HuaweiCloudDnsProvider.MergeValue(null, "v1");
        Assert.Equal(new[] { "v1" }, result);
    }

    // H2: MergeValue with a quoted same value strips quotes and dedupes; result stays ["v1"]
    [Fact]
    public void H2_MergeValue_QuotedSameValue_Idempotent()
    {
        var result = HuaweiCloudDnsProvider.MergeValue(new[] { "\"v1\"" }, "v1");
        Assert.Equal(new[] { "v1" }, result);
    }

    // H3: MergeValue with two different values keeps both
    [Fact]
    public void H3_MergeValue_DifferentValue_Appends()
    {
        var result = HuaweiCloudDnsProvider.MergeValue(new[] { "v1" }, "v2");
        Assert.Equal(new[] { "v1", "v2" }, result);
    }

    // H4: RemoveValue strips quotes on both sides when matching the value to drop
    [Fact]
    public void H4_RemoveValue_QuotedValue_RemovesCorrectly()
    {
        var result = HuaweiCloudDnsProvider.RemoveValue(new[] { "\"v1\"", "v2" }, "v1");
        Assert.Equal(new[] { "v2" }, result);
    }

    // H5: RemoveValue on a non-existent value must not delete anything
    [Fact]
    public void H5_RemoveValue_NonExistentValue_NoChange()
    {
        var result = HuaweiCloudDnsProvider.RemoveValue(new[] { "v1" }, "v9");
        Assert.Equal(new[] { "v1" }, result);
    }

    // H6: the instantiated ProviderType is "huaweicloud"
    [Fact]
    public void H6_ProviderType_ReturnsHuaweicloud()
    {
        var provider = new HuaweiCloudDnsProvider(NullLogger<HuaweiCloudDnsProvider>.Instance);
        Assert.Equal("huaweicloud", provider.ProviderType);
    }

    // H7: BuildClient with an empty Region throws InvalidOperationException mentioning the region
    [Fact]
    public void H7_BuildClient_EmptyRegion_ThrowsInvalidOperationException()
    {
        var config = new DnsAuthConfig { AccessKeyId = "x", AccessKeySecret = "y", Region = "" };
        var ex = Assert.Throws<InvalidOperationException>(() => HuaweiCloudDnsProvider.BuildClient(config));
        Assert.Contains("region", ex.Message);
    }

    // H8: after ServiceCollection registration, GetServices yields exactly one HuaweiCloudDnsProvider instance
    [Fact]
    public void H8_DI_RegistersExactlyOneHuaweiCloudProvider()
    {
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddScoped<CertOwl.Core.Abstractions.IDnsProvider, CertOwl.CloudPlatforms.HuaweiCloud.HuaweiCloudDnsProvider>();
        var sp = services.BuildServiceProvider();
        var instances = sp.GetServices<CertOwl.Core.Abstractions.IDnsProvider>();
        var list = instances.ToList();
        Assert.Single(list);
        Assert.IsType<HuaweiCloudDnsProvider>(list[0]);
    }
}
