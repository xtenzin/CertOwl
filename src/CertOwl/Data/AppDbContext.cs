using CertOwl.Models;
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

        // ActivityLog → Domain: set null on delete
        modelBuilder.Entity<ActivityLog>()
            .HasOne<Domain>()
            .WithMany()
            .HasForeignKey(al => al.DomainId)
            .OnDelete(DeleteBehavior.SetNull);
    }
}
