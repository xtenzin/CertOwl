using CertOwl.Core.Models;
using Microsoft.EntityFrameworkCore;

namespace CertOwl.Data;

/// <summary>EF Core database context.</summary>
public class AppDbContext : DbContext
{
    public AppDbContext(DbContextOptions<AppDbContext> options) : base(options) { }

    public DbSet<DnsAuthConfig> DnsAuthConfigs { get; set; } = null!;
    public DbSet<Domain> Domains { get; set; } = null!;
    public DbSet<Certificate> Certificates { get; set; } = null!;
    public DbSet<ActivityLog> ActivityLogs { get; set; } = null!;
    public DbSet<PublicIpSource> PublicIpSources { get; set; } = null!;
    public DbSet<DdnsRecord> DdnsRecords { get; set; } = null!;
    public DbSet<WebhookConfig> WebhookConfigs { get; set; } = null!;
    public DbSet<AppSetting> AppSettings { get; set; } = null!;

    protected override void OnModelCreating(ModelBuilder modelBuilder)
    {
        base.OnModelCreating(modelBuilder);

        // Domain → DnsAuthConfig: restrict delete
        modelBuilder.Entity<Domain>()
            .HasOne(d => d.DnsAuthConfig)
            .WithMany()
            .HasForeignKey(d => d.DnsAuthConfigId)
            .OnDelete(DeleteBehavior.Restrict);

        // Certificate → Domain: restrict delete
        modelBuilder.Entity<Certificate>()
            .HasOne<Domain>()
            .WithMany()
            .HasForeignKey(c => c.DomainId)
            .OnDelete(DeleteBehavior.Restrict);

        // DdnsRecord → DnsAuthConfig: restrict delete (rule 28: referenced configs cannot be removed)
        modelBuilder.Entity<DdnsRecord>()
            .HasOne(d => d.DnsAuthConfig)
            .WithMany()
            .HasForeignKey(d => d.DnsAuthConfigId)
            .OnDelete(DeleteBehavior.Restrict);

        // DdnsRecord → PublicIpSource: restrict delete (rule 28: referenced IP sources cannot be removed)
        modelBuilder.Entity<DdnsRecord>()
            .HasOne(d => d.IpSource)
            .WithMany()
            .HasForeignKey(d => d.IpSourceId)
            .OnDelete(DeleteBehavior.Restrict);

        // DdnsRecord: one record per domain name (rule 25)
        modelBuilder.Entity<DdnsRecord>()
            .HasIndex(d => d.Domain)
            .IsUnique();

        // ActivityLog: lookup an entity's operation history by target type + id (P2-03 TB01-004)
        modelBuilder.Entity<ActivityLog>()
            .HasIndex(al => new { al.TargetType, al.TargetId });

        // AppSetting: Key is the primary key (P2-03 TB01-008); a string key named Key is not
        // inferred as the entity key the way a property named Id is.
        modelBuilder.Entity<AppSetting>().HasKey(s => s.Key);
    }
}
