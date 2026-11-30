using System.Security.Cryptography.X509Certificates;
using Certes;
using Certes.Acme;

namespace CertOwl.Services;

/// <summary>Real issuance implementation based on Certes (DNS-01 domain validation, Let's Encrypt production/staging directories).</summary>
/// <remarks>
/// Shapes verified by reflection (Certes 4.1.0): AcmeContext(Uri, IKey), NewAccount(string, bool) (extension method),
/// NewOrder(IList&lt;string&gt;), authz.Dns() → KeyAuthz/Validate(), Generate(CsrInfo, IKey) → CertificateChain.ToPem(),
/// KeyFactory.NewKey/FromPem; IKey extends IEncodable, hence ToPem() exists.
/// </remarks>
public class CertesIssuer : IIssuer
{
    private readonly ILogger<CertesIssuer> _logger;

    /// <summary>Constructor.</summary>
    /// <param name="logger">Logger.</param>
    public CertesIssuer(ILogger<CertesIssuer> logger)
    {
        _logger = logger;
    }

    /// <inheritdoc />
    public async Task<IssueOutcome> IssueAsync(IssueRequest request, CancellationToken ct = default)
    {
        var baseDomain = IssuanceService.GetBaseDomain(request.DnsNames[0]);
        var recordName = IssuanceService.GetTxtRecordName(baseDomain);
        var addedValues = new List<string>();
        try
        {
            var accountKey = LoadOrCreateAccountKey(request.AccountKeyPath);
            var server = request.UseStagingCa
                ? WellKnownServers.LetsEncryptStagingV2
                : WellKnownServers.LetsEncryptV2;
            var ctx = new AcmeContext(server, accountKey);
            await ctx.NewAccount(request.ContactEmail, true);
            var order = await ctx.NewOrder(request.DnsNames.ToList());

            foreach (var authz in await order.Authorizations())
            {
                var challenge = await authz.Dns();
                var value = IssuanceService.GetTxtValue(challenge.KeyAuthz);
                await request.DnsProvider.AddTxtAsync(baseDomain, recordName, value, request.DnsCredential, ct);
                addedValues.Add(value);
                await Task.Delay(TimeSpan.FromSeconds(request.DnsPropagationSeconds), ct);
                await challenge.Validate();
            }

            var certKey = KeyFactory.NewKey(KeyAlgorithm.ES256);
            var chain = await order.Generate(new CsrInfo(), certKey);
            var fullchain = chain.ToPem();
            var notAfter = X509Certificate2.CreateFromPem(fullchain).NotAfter;
            return new IssueOutcome(true, null, fullchain, certKey.ToPem(), notAfter);
        }
        catch (Exception ex)
        {
            _logger.LogWarning("Certificate issuance failed for {Domain}: {Msg}", baseDomain, ex.Message);
            return new IssueOutcome(false, ex.Message);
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
