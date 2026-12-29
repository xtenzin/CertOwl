using CertOwl.Core.Abstractions;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;

namespace CertOwl.CertsIssuers.LetsEncrypt;

/// <summary>
/// Factory for the Let's Encrypt issuer implementations, for unit tests and small-scale use
/// (CI13-003). The ACME directory is pinned by each implementation, so no endpoint is passed in.
/// </summary>
public static class LetsEncryptFactory
{
    /// <summary>Creates the production issuer.</summary>
    /// <param name="loggerFactory">Optional logger factory; a null logger is used when omitted.</param>
    /// <returns>The issuer abstraction talking to the production directory.</returns>
    public static IIssuer CreateProductionIssuer(ILoggerFactory? loggerFactory = null) =>
        new LetsEncryptProductionIssuer(CreateLogger<LetsEncryptProductionIssuer>(loggerFactory));

    /// <summary>Creates the staging (testing) issuer.</summary>
    /// <param name="loggerFactory">Optional logger factory; a null logger is used when omitted.</param>
    /// <returns>The issuer abstraction talking to the staging directory.</returns>
    public static IIssuer CreateTestIssuer(ILoggerFactory? loggerFactory = null) =>
        new LetsEncryptTestIssuer(CreateLogger<LetsEncryptTestIssuer>(loggerFactory));

    private static ILogger<T> CreateLogger<T>(ILoggerFactory? loggerFactory) =>
        (loggerFactory ?? NullLoggerFactory.Instance).CreateLogger<T>();
}
