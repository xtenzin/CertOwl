using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using Microsoft.Extensions.Logging;

namespace CertOwl.Services;

/// <summary>
/// Syncs an issued certificate to the cloud provider's certificate hosting.
/// Emits a step report in the same shape as DNS checks (business codes + args, no wording).
/// The hosting services have no update call, so the flow is: list hosted certificates by name,
/// import the new version, delete the replaced ones. A failed delete does not undo a successful
/// import — the report shows the leftover ids so the user can clean up.
/// The client is picked by the config's provider type; the provider gate lists the registered
/// hosting clients, so a new vendor is supported by registering its client.
/// </summary>
public class CertificateSyncService
{
    private readonly IEnumerable<IScmClient> _clients;
    private readonly ILogger<CertificateSyncService> _logger;

    /// <summary>Constructor.</summary>
    /// <param name="clients">Registered certificate hosting clients, one per supported provider.</param>
    /// <param name="logger">Logger.</param>
    public CertificateSyncService(IEnumerable<IScmClient> clients, ILogger<CertificateSyncService> logger)
    {
        _clients = clients;
        _logger = logger;
    }

    /// <summary>Provider types with hosting support; callers use it to gate auto-sync attempts.</summary>
    public IEnumerable<string> SupportedProviders => _clients.Select(c => c.ProviderType);

    /// <summary>True when a provider has a registered hosting client.</summary>
    /// <param name="providerType">DnsAuthConfig.ProviderType value.</param>
    public bool IsSupported(string providerType) =>
        _clients.Any(c => string.Equals(c.ProviderType, providerType, StringComparison.OrdinalIgnoreCase));

    /// <summary>Syncs one certificate to the hosting of its domain's bound provider.</summary>
    /// <param name="cert">Certificate entity (PEM contents loaded).</param>
    /// <param name="domain">Domain entity with DnsAuthConfig loaded.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Step report; report code <see cref="SyncCodes.SyncHosting"/>.</returns>
    public Task<DnsCheckReport> SyncToHostingAsync(Certificate cert, Domain domain, CancellationToken ct = default) =>
        SyncToHostingAsync(cert, domain, domain.DnsAuthConfig, ct);

    /// <summary>Syncs one certificate to the hosting of one explicit credential config; the config
    /// may belong to any registered provider and need not be the domain's bound one.</summary>
    /// <param name="cert">Certificate entity (PEM contents loaded).</param>
    /// <param name="domain">Domain entity (supplies the domain name behind the certificate name).</param>
    /// <param name="config">Credential config whose provider hosts the certificate.</param>
    /// <param name="ct">Cancellation token.</param>
    /// <returns>Step report; report code <see cref="SyncCodes.SyncHosting"/>.</returns>
    public async Task<DnsCheckReport> SyncToHostingAsync(Certificate cert, Domain domain, DnsAuthConfig config, CancellationToken ct = default)
    {
        var name = SyncCodes.ScmCertName(domain.Name);
        var args = new Dictionary<string, string>
        {
            ["domain"] = domain.Name,
            ["cert_name"] = name,
            ["cert_id"] = cert.Id.ToString(),
        };

        var steps = new List<DnsCheckStep>();
        void SkipRest(params string[] codes) =>
            steps.AddRange(codes.Select(c => new DnsCheckStep(c, DnsCheckStatus.Skipped)));

        // 1. PEM data present
        if (string.IsNullOrWhiteSpace(cert.FullchainPem) || string.IsNullOrWhiteSpace(cert.KeyPem))
        {
            steps.Add(new DnsCheckStep(SyncCodes.StepCertData, DnsCheckStatus.Failed, new Dictionary<string, string>
            {
                ["error_code"] = DnsCheckCodes.ErrState,
                ["reason"] = "pem-missing",
            }));
            SkipRest(DnsCheckCodes.StepDnsConfig, DnsCheckCodes.StepRegion, SyncCodes.StepScmList, SyncCodes.StepScmImport, SyncCodes.StepScmDeleteOld);
            return new DnsCheckReport(SyncCodes.SyncHosting, steps, args);
        }
        steps.Add(new DnsCheckStep(SyncCodes.StepCertData, DnsCheckStatus.Passed, new Dictionary<string, string>
        {
            ["expires_at"] = cert.ExpiresAt.ToString("yyyy-MM-dd"),
            ["issued_at"] = cert.IssuedAt.ToString("yyyy-MM-dd"),
        }));

        // 2. credential config + provider gate
        if (config == null)
        {
            steps.Add(new DnsCheckStep(DnsCheckCodes.StepDnsConfig, DnsCheckStatus.Failed));
            SkipRest(DnsCheckCodes.StepRegion, SyncCodes.StepScmList, SyncCodes.StepScmImport, SyncCodes.StepScmDeleteOld);
            return new DnsCheckReport(SyncCodes.SyncHosting, steps, args);
        }
        args["config_name"] = string.IsNullOrWhiteSpace(config.Name) ? $"#{config.Id}" : config.Name;
        args["provider_key"] = config.ProviderType;
        args["provider"] = DnsProviderRegistry.GetDisplayName(config.ProviderType);
        var scm = _clients.FirstOrDefault(c => string.Equals(c.ProviderType, config.ProviderType, StringComparison.OrdinalIgnoreCase));
        if (scm == null)
        {
            steps.Add(new DnsCheckStep(DnsCheckCodes.StepProvider, DnsCheckStatus.Failed, new Dictionary<string, string>
            {
                ["provider_key"] = config.ProviderType,
                ["provider"] = args["provider"],
            }));
            SkipRest(DnsCheckCodes.StepRegion, SyncCodes.StepScmList, SyncCodes.StepScmImport, SyncCodes.StepScmDeleteOld);
            return new DnsCheckReport(SyncCodes.SyncHosting, steps, args);
        }

        // 3. region: regional services need the credential's region; global / fixed-region
        // services report their own service region
        if (scm.RegionRequired && string.IsNullOrWhiteSpace(config.Region))
        {
            steps.Add(new DnsCheckStep(DnsCheckCodes.StepRegion, DnsCheckStatus.Failed, new Dictionary<string, string>
            {
                ["error_code"] = DnsCheckCodes.ErrState,
                ["reason"] = "region-missing",
                ["provider"] = args["provider"],
            }));
            SkipRest(SyncCodes.StepScmList, SyncCodes.StepScmImport, SyncCodes.StepScmDeleteOld);
            return new DnsCheckReport(SyncCodes.SyncHosting, steps, args);
        }
        var region = scm.EffectiveRegion(config);
        steps.Add(new DnsCheckStep(DnsCheckCodes.StepRegion, DnsCheckStatus.Passed, new Dictionary<string, string>
        {
            ["region"] = region,
            ["provider"] = args["provider"],
        }));

        // 4. list hosted certificates (find the previous versions of this name)
        IReadOnlyList<(string Id, string Name)> hosted;
        try
        {
            hosted = await scm.ListAsync(config, ct);
            var oldIds = hosted.Where(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase)).Select(c => c.Id).ToList();
            var listArgs = new Dictionary<string, string> { ["cert_name"] = name, ["total"] = hosted.Count.ToString() };
            if (oldIds.Count > 0)
                listArgs["old_ids"] = string.Join(", ", oldIds);
            steps.Add(new DnsCheckStep(SyncCodes.StepScmList, DnsCheckStatus.Passed, listArgs));
        }
        catch (Exception e)
        {
            var (_, listErrArgs) = scm.DescribeError(e, config.Region, SyncCodes.StepScmList);
            steps.Add(new DnsCheckStep(SyncCodes.StepScmList, DnsCheckStatus.Failed, listErrArgs));
            SkipRest(SyncCodes.StepScmImport, SyncCodes.StepScmDeleteOld);
            return new DnsCheckReport(SyncCodes.SyncHosting, steps, args);
        }

        // 5. import the new version
        string newId;
        try
        {
            var (leaf, chain) = SplitFullchain(cert.FullchainPem);
            newId = await scm.ImportAsync(config, name, leaf, cert.KeyPem, chain, ct);
            steps.Add(new DnsCheckStep(SyncCodes.StepScmImport, DnsCheckStatus.Passed, new Dictionary<string, string>
            {
                ["cert_name"] = name,
                ["new_id"] = newId,
            }));
        }
        catch (Exception e)
        {
            var (_, importArgs) = scm.DescribeError(e, config.Region, SyncCodes.StepScmImport);
            steps.Add(new DnsCheckStep(SyncCodes.StepScmImport, DnsCheckStatus.Failed, importArgs));
            SkipRest(SyncCodes.StepScmDeleteOld);
            return new DnsCheckReport(SyncCodes.SyncHosting, steps, args);
        }

        // 6. delete replaced versions (import already succeeded: a failure here is reported, not
        // fatal). The vendor may deduplicate identical uploads and return the id of the existing
        // certificate; that id must never enter the delete list, or the sync would remove the
        // certificate it just "imported" (seen live on Tencent Cloud SSL 2.0). The Aliyun import
        // deletes the replaced versions itself (CAS rejects duplicate names), so re-list to get
        // the live state; a failed re-list keeps the stale pre-import list, which can only name
        // certificates that no longer exist (their deletes then fail harmlessly).
        IReadOnlyList<(string Id, string Name)> current = hosted;
        try
        {
            current = await scm.ListAsync(config, ct);
        }
        catch (Exception e)
        {
            _logger.LogWarning(e, "Could not re-list hosted certificates after importing {Domain}; deleting from the pre-import list", domain.Name);
        }
        var replaced = current
            .Where(c => string.Equals(c.Name, name, StringComparison.OrdinalIgnoreCase) && !string.Equals(c.Id, newId, StringComparison.Ordinal))
            .Select(c => c.Id)
            .ToList();
        if (replaced.Count == 0)
        {
            steps.Add(new DnsCheckStep(SyncCodes.StepScmDeleteOld, DnsCheckStatus.Passed, new Dictionary<string, string>
            {
                ["cert_name"] = name,
                ["replaced"] = "0",
            }));
            _logger.LogInformation("Synced certificate {Domain} to hosting as {Name} (id={Id})", domain.Name, name, newId);
            return new DnsCheckReport(SyncCodes.SyncHosting, steps, args);
        }
        var failedDelete = new List<string>();
        foreach (var oldId in replaced)
        {
            try
            {
                await scm.DeleteAsync(config, oldId, ct);
            }
            catch (Exception e)
            {
                failedDelete.Add(oldId);
                _logger.LogWarning("Synced {Domain} to hosting (new id={NewId}) but failed to delete old id={OldId}", domain.Name, newId, oldId);
                _ = e;
            }
        }
        if (failedDelete.Count == 0)
        {
            steps.Add(new DnsCheckStep(SyncCodes.StepScmDeleteOld, DnsCheckStatus.Passed, new Dictionary<string, string>
            {
                ["cert_name"] = name,
                ["replaced"] = replaced.Count.ToString(),
            }));
            _logger.LogInformation("Synced certificate {Domain} to hosting as {Name} (new id={Id}, replaced {Count})", domain.Name, name, newId, replaced.Count);
        }
        else
        {
            var delArgs = new Dictionary<string, string>
            {
                ["error_code"] = DnsCheckCodes.ErrHttpForbidden,
                ["cert_name"] = name,
                ["new_id"] = newId,
                ["leftover_ids"] = string.Join(", ", failedDelete),
                ["action"] = scm.ActionForStep(SyncCodes.StepScmDeleteOld) ?? string.Empty,
            };
            steps.Add(new DnsCheckStep(SyncCodes.StepScmDeleteOld, DnsCheckStatus.Failed, delArgs));
        }
        return new DnsCheckReport(SyncCodes.SyncHosting, steps, args);
    }

    /// <summary>Splits a fullchain into (leaf, chain); chain is empty when the file holds a single certificate.</summary>
    /// <param name="fullchain">fullchain.pem contents.</param>
    /// <returns>Leaf certificate and remaining chain.</returns>
    public static (string Leaf, string Chain) SplitFullchain(string fullchain)
    {
        const string begin = "-----BEGIN CERTIFICATE-----";
        var first = fullchain.IndexOf(begin, StringComparison.Ordinal);
        if (first < 0)
            return (fullchain, string.Empty);
        var second = fullchain.IndexOf(begin, first + begin.Length, StringComparison.Ordinal);
        if (second < 0)
            return (fullchain.TrimEnd(), string.Empty);
        return (fullchain[..second].TrimEnd(), fullchain[second..].TrimEnd());
    }
}
