using System.Security.Cryptography;
using CertOwl.Data;
using CertOwl.Models;
using Microsoft.EntityFrameworkCore;

namespace CertOwl.Services;

/// <summary>Certificate issuance and renewal business logic.</summary>
public class CertificateService
{
    private readonly AppDbContext _db;
    private readonly IssuanceService _issuanceService;
    private readonly ILogger<CertificateService> _logger;

    public CertificateService(AppDbContext db, IssuanceService issuanceService, ILogger<CertificateService> logger)
    {
        _db = db;
        _issuanceService = issuanceService;
        _logger = logger;
    }

    /// <summary>Issues a new certificate.</summary>
    public async Task<IssuanceResult> IssueCertificateAsync(int domainId)
    {
        // FindAsync looks up by primary key; Include on empty navigation properties would filter rows out in the InMemory provider
        var domain = await _db.Domains.FindAsync(domainId);
        if (domain == null)
            return new IssuanceResult(false, Rcodes.Msg(Rcodes.DomainNotFound, "Domain not found."));

        // Verify the DNS credential config exists
        var dnsConfig = await _db.DnsAuthConfigs.FindAsync(domain.DnsAuthConfigId);
        if (dnsConfig == null)
            return new IssuanceResult(false, Rcodes.Msg(Rcodes.ConfigNotFound, "DNS auth config not found."));

        _logger.LogInformation("Issuing certificate for domain: {Domain}, provider: {Provider}", domain.Name, dnsConfig.ProviderType);

        var result = await _issuanceService.IssueAsync(domain, dnsConfig);

        if (result.Success)
        {
            var certPath = _issuanceService.GetCertDir(domain.Name);

            // Read the generated certificate contents
            var fullchainPath = Path.Combine(certPath, "fullchain.pem");
            var keyPath = Path.Combine(certPath, "key.pem");
            var fullchain = File.Exists(fullchainPath) ? File.ReadAllText(fullchainPath) : string.Empty;
            var keyPem = File.Exists(keyPath) ? File.ReadAllText(keyPath) : string.Empty;

            var notAfter = (DateTime?)null;
            try { notAfter = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(fullchain).NotAfter; } catch { /* fall back to 90 days for fake data or empty files */ }

            var entity = new Certificate
            {
                DomainId = domain.Id,
                DomainName = domain.Name,
                Type = domain.Type,
                Issuer = "Let's Encrypt",
                CertPath = certPath,
                FullchainPem = fullchain,
                KeyPem = keyPem,
                IssuedAt = DateTime.UtcNow,
                ExpiresAt = notAfter ?? DateTime.UtcNow.AddDays(90),
                Status = "Issued",
                RenewalCount = 0,
                CreatedAt = DateTime.UtcNow,
                UpdatedAt = DateTime.UtcNow
            };
            _db.Certificates.Add(entity);
            domain.Status = "Issued";
            domain.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
        }
        else
        {
            domain.Status = "Pending";
            domain.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
        }

        return result;
    }

    /// <summary>Renews a certificate.</summary>
    public async Task<IssuanceResult> RenewCertificateAsync(int certificateId, CancellationToken ct = default)
    {
        var cert = await _db.Certificates.FindAsync(certificateId);
        if (cert == null)
            return new IssuanceResult(false, Rcodes.Msg(Rcodes.CertNotFound, "Certificate not found."));

        var domain = await _db.Domains.FindAsync(cert.DomainId);
        if (domain == null)
            return new IssuanceResult(false, Rcodes.Msg(Rcodes.DomainNotFound, "Domain not found."));

        var dnsConfig = await _db.DnsAuthConfigs.FindAsync(domain.DnsAuthConfigId);
        if (dnsConfig == null)
            return new IssuanceResult(false, Rcodes.Msg(Rcodes.ConfigNotFound, "DNS auth config not found."));

        _logger.LogInformation("Renewing certificate id={Id} for domain: {Domain}", certificateId, cert.DomainName);

        var result = await _issuanceService.RenewAsync(domain, dnsConfig, ct);

        if (result.Success)
        {
            var certPath = cert.CertPath;

            var fullchainPath = Path.Combine(certPath, "fullchain.pem");
            var keyPath = Path.Combine(certPath, "key.pem");
            cert.FullchainPem = File.Exists(fullchainPath) ? File.ReadAllText(fullchainPath) : cert.FullchainPem;
            cert.KeyPem = File.Exists(keyPath) ? File.ReadAllText(keyPath) : cert.KeyPem;

            var notAfter = (DateTime?)null;
            try { notAfter = System.Security.Cryptography.X509Certificates.X509Certificate2.CreateFromPem(cert.FullchainPem).NotAfter; } catch { /* fall back to 90 days for fake data or empty files */ }
            cert.IssuedAt = DateTime.UtcNow;
            cert.ExpiresAt = notAfter ?? DateTime.UtcNow.AddDays(90);
            cert.Status = "Issued";
            cert.RenewalCount++;
            cert.UpdatedAt = DateTime.UtcNow;

            domain.Status = "Issued";
            domain.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
        }
        else
        {
            cert.Status = "RenewFailed";
            cert.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();
        }

        return result;
    }

    /// <summary>Checks certificates nearing expiry and triggers their renewal (called by the scheduled task). Returns the ids of certificates renewed successfully.</summary>
    public async Task<List<int>> CheckAndRenewExpiringAsync(int daysBeforeExpire = 10, CancellationToken ct = default)
    {
        var cutoff = DateTime.UtcNow.AddDays(daysBeforeExpire);
        var expiringCerts = await _db.Certificates
            .Where(c => c.Status == "Issued" && c.ExpiresAt <= cutoff)
            .ToListAsync();

        var renewedIds = new List<int>();
        foreach (var cert in expiringCerts)
        {
            cert.Status = "Renewing";
            cert.UpdatedAt = DateTime.UtcNow;
            await _db.SaveChangesAsync();

            var result = await RenewCertificateAsync(cert.Id, ct);
            if (result.Success)
                renewedIds.Add(cert.Id);
        }

        return renewedIds;
    }
}
