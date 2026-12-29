using CertOwl.Core.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CertOwl.CloudPlatforms.TencentCloud;

/// <summary>
/// Factory for the Tencent Cloud platform components, for unit tests and small-scale use
/// (CI13-003). Credentials are passed per call on the returned abstractions; the factory holds none.
/// </summary>
public static class TencentCloudFactory
{
    /// <summary>Creates the DNS TXT challenge operator.</summary>
    /// <param name="loggerFactory">Optional logger factory; a null logger is used when omitted.</param>
    /// <returns>The DNS provider abstraction.</returns>
    public static IDnsProvider CreateDnsProvider(ILoggerFactory? loggerFactory = null) =>
        new TencentCloudDnsProvider(CreateLogger(loggerFactory));

    /// <summary>Creates the DDNS record operator.</summary>
    /// <param name="loggerFactory">Optional logger factory; a null logger is used when omitted.</param>
    /// <returns>The record operator abstraction.</returns>
    public static IDnsRecordOperator CreateRecordOperator(ILoggerFactory? loggerFactory = null) =>
        new TencentCloudDnsProvider(CreateLogger(loggerFactory));

    /// <summary>Creates the certificate hosting client.</summary>
    /// <param name="loggerFactory">Optional logger factory; the parameterless production client is used when omitted.</param>
    /// <returns>The SCM client abstraction.</returns>
    public static IScmClient CreateScmClient(ILoggerFactory? loggerFactory = null) =>
        loggerFactory == null ? new TencentSslScmClient() : new TencentSslScmClient(loggerFactory.CreateLogger<TencentSslScmClient>());

    /// <summary>Creates the CDN certificate client.</summary>
    /// <param name="loggerFactory">Optional logger factory; the parameterless production client is used when omitted.</param>
    /// <returns>The CDN client abstraction.</returns>
    public static ICdnClient CreateCdnClient(ILoggerFactory? loggerFactory = null) =>
        loggerFactory == null ? new TencentCdnClient() : new TencentCdnClient(loggerFactory.CreateLogger<TencentCdnClient>());

    private static ILogger<TencentCloudDnsProvider> CreateLogger(ILoggerFactory? loggerFactory) =>
        (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<TencentCloudDnsProvider>();
}
