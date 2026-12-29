using System.Security.Cryptography.X509Certificates;
using Certes;
using Certes.Acme;
using CertOwl.Core;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using Microsoft.Extensions.Logging;

namespace CertOwl.CertsIssuers.LetsEncrypt;

/// <summary>
/// Shared Certes-based DNS-01 issuance flow. Each concrete issuer pins its own ACME directory
/// (CI13-004: the directory address is owned by the implementation, never hardcoded upstream)
/// and its own provider string; the flow itself lives here once.
/// </summary>
/// <remarks>
/// Shapes verified by reflection (Certes 4.1.0): AcmeContext(Uri, IKey), NewAccount(string, bool) (extension method),
/// NewOrder(IList&lt;string&gt;), authz.Dns() → KeyAuthz/Validate(), Generate(CsrInfo, IKey) → CertificateChain.ToPem(),
/// KeyFactory.NewKey/FromPem; IKey extends IEncodable, hence ToPem() exists.
/// </remarks>
internal abstract class CertesIssuerBase : IIssuer
{
    private readonly ILogger _logger;

    /// <summary>Constructor.</summary>
    /// <param name="logger">Logger for failure diagnostics.</param>
    protected CertesIssuerBase(ILogger logger)
    {
        _logger = logger;
    }

    /// <summary>The ACME directory this issuer talks to; owned by the concrete implementation.</summary>
    protected abstract Uri AcmeServer { get; }

    /// <inheritdoc />
    public abstract string ProviderType { get; }

    /// <inheritdoc />
    public async Task<IssueOutcome> IssueAsync(IssueRequest request, CancellationToken ct = default)
    {
        var baseDomain = DomainNames.GetBaseDomain(request.DnsNames[0]);
        var recordName = AcmeDns01.GetTxtRecordName(baseDomain);
        var addedValues = new List<string>();
        try
        {
            var accountKey = LoadOrCreateAccountKey(request.AccountKeyPath);
            var ctx = new AcmeContext(AcmeServer, accountKey);
            await ctx.NewAccount(request.ContactEmail, true);
            var order = await ctx.NewOrder(request.DnsNames.ToList());

            foreach (var authz in await order.Authorizations())
            {
                var challenge = await authz.Dns();
                var value = AcmeDns01.GetTxtValue(challenge.KeyAuthz);
                await request.DnsProvider.AddTxtAsync(baseDomain, recordName, value, request.DnsCredential, ct);
                addedValues.Add(value);
                await Task.Delay(TimeSpan.FromSeconds(request.DnsPropagationSeconds), ct);
                await challenge.Validate();
                // Validate() completes even when the CA rejects the challenge; re-read the
                // authorization so the rejection (and its reason) surfaces here instead of as
                // an opaque finalize failure minutes later.
                await ThrowIfInvalidAsync(authz, recordName, ct);
            }

            var certKey = KeyFactory.NewKey(KeyAlgorithm.ES256);
            var chain = await order.Generate(new CsrInfo(), certKey);
            var fullchain = chain.ToPem();
            var notAfter = X509Certificate2.CreateFromPem(fullchain).NotAfter;
            return new IssueOutcome(true, null, fullchain, certKey.ToPem(), notAfter);
        }
        catch (Exception ex)
        {
            _logger.LogWarning(ex, "Certificate issuance failed for {Domain}", baseDomain);
            return new IssueOutcome(false, Flatten(ex));
        }
        finally
        {
            // Clean up every written TXT regardless of outcome to avoid leftovers; delete failures are only logged (CancellationToken.None guarantees execution)
            foreach (var value in addedValues)
            {
                try
                {
                    await request.DnsProvider.RemoveTxtAsync(baseDomain, recordName, value, request.DnsCredential, CancellationToken.None);
                }
                catch (Exception ex)
                {
                    _logger.LogWarning("Failed to delete TXT record {Record}: {Msg}", recordName, ex.Message);
                }
            }
        }
    }

    /// <summary>Throws when the CA marked the authorization invalid, carrying the challenge error detail.</summary>
    /// <param name="authz">Authorization just validated.</param>
    /// <param name="recordName">TXT record name used for the challenge.</param>
    /// <param name="ct">Cancellation token.</param>
    private async Task ThrowIfInvalidAsync(Certes.Acme.IAuthorizationContext authz, string recordName, CancellationToken ct)
    {
        string status;
        try
        {
            dynamic resource = await authz.Resource();
            status = resource.status;
        }
        catch (Exception e)
        {
            // A failed status re-read must not mask the issuance result; the finalize step still reports.
            _logger.LogDebug(e, "Could not re-read the authorization status for {Record}", recordName);
            return;
        }
        if (!"invalid".Equals(status, StringComparison.OrdinalIgnoreCase))
            return;
        var detail = string.Empty;
        try
        {
            dynamic resource = await authz.Resource();
            foreach (dynamic ch in resource.challenges)
            {
                if ("invalid".Equals((string)ch.status, StringComparison.OrdinalIgnoreCase) && ch.error != null)
                    detail = $"{ch.error.type}: {ch.error.detail}";
            }
        }
        catch
        {
            // Keep whatever detail was collected; shape differences must not hide the failure.
        }
        throw new InvalidOperationException(
            $"DNS-01 validation failed for {recordName}" + (detail.Length > 0 ? $" ({detail})" : string.Empty));
    }

    /// <summary>Joins an exception and its inner exceptions into one message, so the root cause
    /// (often wrapped inside a provider SDK exception) reaches the UI and the log.</summary>
    /// <param name="ex">Failure to flatten.</param>
    /// <returns>Messages joined outermost-first with " | " separators.</returns>
    internal static string Flatten(Exception ex)
    {
        var parts = new List<string>();
        for (var e = ex; e != null; e = e.InnerException)
        {
            var msg = e.Message.Trim();
            if (msg.Length > 0 && !parts.Contains(msg))
                parts.Add(msg);
        }
        return string.Join(" | ", parts);
    }

    /// <summary>Loads the account key PEM; when missing, generates a new ES256 key and persists it (the path must live inside the /data volume — recreating the account risks CA rate limits).</summary>
    /// <param name="path">Account key PEM path.</param>
    /// <returns>Certes account key.</returns>
    public static IKey LoadOrCreateAccountKey(string path)
    {
        if (File.Exists(path))
            return KeyFactory.FromPem(File.ReadAllText(path));

        var key = KeyFactory.NewKey(KeyAlgorithm.ES256);
        var dir = Path.GetDirectoryName(path);
        if (!string.IsNullOrEmpty(dir))
            Directory.CreateDirectory(dir);
        File.WriteAllText(path, key.ToPem());
        return key;
    }
}

/// <summary>The production Let's Encrypt issuer (RFC 8555 directory V2).</summary>
internal sealed class LetsEncryptProductionIssuer : CertesIssuerBase
{
    /// <summary>Constructor.</summary>
    /// <param name="logger">Logger for failure diagnostics.</param>
    public LetsEncryptProductionIssuer(ILogger<LetsEncryptProductionIssuer> logger)
        : base(logger)
    {
    }

    /// <inheritdoc />
    public override string ProviderType => LetsEncryptIssuerIds.Production;

    /// <inheritdoc />
    protected override Uri AcmeServer => WellKnownServers.LetsEncryptV2;
}

/// <summary>The staging (testing) Let's Encrypt issuer; issuing here does not consume production rate limits.</summary>
internal sealed class LetsEncryptTestIssuer : CertesIssuerBase
{
    /// <summary>Constructor.</summary>
    /// <param name="logger">Logger for failure diagnostics.</param>
    public LetsEncryptTestIssuer(ILogger<LetsEncryptTestIssuer> logger)
        : base(logger)
    {
    }

    /// <inheritdoc />
    public override string ProviderType => LetsEncryptIssuerIds.Test;

    /// <inheritdoc />
    protected override Uri AcmeServer => WellKnownServers.LetsEncryptStagingV2;
}
