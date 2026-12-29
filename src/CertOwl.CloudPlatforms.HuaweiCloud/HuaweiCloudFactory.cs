using CertOwl.Core.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CertOwl.CloudPlatforms.HuaweiCloud;

/// <summary>
/// Factory for the Huawei Cloud platform components, for unit tests and small-scale use
/// (CI13-003). Credentials are passed per call on the returned abstractions; the factory holds none.
/// </summary>
public static class HuaweiCloudFactory
{
    /// <summary>Creates the DNS TXT challenge operator.</summary>
    /// <param name="loggerFactory">Optional logger factory; a null logger is used when omitted.</param>
    /// <returns>The DNS provider abstraction.</returns>
    public static IDnsProvider CreateDnsProvider(ILoggerFactory? loggerFactory = null) =>
        new HuaweiCloudDnsProvider(CreateLogger(loggerFactory));

    /// <summary>Creates the DDNS record operator.</summary>
    /// <param name="loggerFactory">Optional logger factory; a null logger is used when omitted.</param>
    /// <returns>The record operator abstraction.</returns>
    public static IDnsRecordOperator CreateRecordOperator(ILoggerFactory? loggerFactory = null) =>
        new HuaweiCloudDnsProvider(CreateLogger(loggerFactory));

    /// <summary>Creates the certificate hosting client.</summary>
    /// <returns>The SCM client abstraction.</returns>
    public static IScmClient CreateScmClient() => new HuaweiCloudScmClient();

    /// <summary>Creates the CDN certificate client.</summary>
    /// <returns>The CDN client abstraction.</returns>
    public static ICdnClient CreateCdnClient() => new HuaweiCloudCdnClient();

    private static ILogger<HuaweiCloudDnsProvider> CreateLogger(ILoggerFactory? loggerFactory) =>
        (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<HuaweiCloudDnsProvider>();
}
