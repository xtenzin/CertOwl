using CertOwl.CertsIssuers.LetsEncrypt;
using CertOwl.CloudPlatforms.Aliyun;
using CertOwl.CloudPlatforms.HuaweiCloud;
using CertOwl.CloudPlatforms.TencentCloud;
using CertOwl.Core.Abstractions;
using CertOwl.Data;
using CertOwl.Middleware;
using CertOwl.Services;
using Microsoft.EntityFrameworkCore;

public class Program
{
    public static void Main(string[] args)
    {
        var builder = WebApplication.CreateBuilder(args);
        builder.Logging.AddConsole();
        builder.Services.AddEndpointsApiExplorer();
        builder.Services.AddSwaggerGen();
        ConsoleBanner.Print();
        Console.WriteLine($"Configuration: Database connection string = {builder.Configuration.GetSection("Database")["ConnectionString"]}");

        // Database connection string comes from configuration (CI04-003: defaults to /data/certowl.db); create the directory and run migrations at startup
        var dbConn = builder.Configuration["Database:ConnectionString"] ?? "Data Source=/data/certowl.db";
        var csb = new Microsoft.Data.Sqlite.SqliteConnectionStringBuilder(dbConn);
        var dataSource = csb.DataSource;
        var dbDir = Path.GetDirectoryName(Path.GetFullPath(dataSource));
        if (!string.IsNullOrEmpty(dbDir))
        {
            Directory.CreateDirectory(dbDir);
        }
        builder.Services.AddDbContext<AppDbContext>(options =>
            options.UseSqlite(dbConn));

        // Controllers and Razor Pages
        builder.Services.AddControllersWithViews()
    .AddJsonOptions(o =>
    {
        // P1-05/P1-06: the JSON wire protocol uses snake_case field names regardless of
        // the implementation language; .NET members stay PascalCase and are mapped here.
        o.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower;
    });
        builder.Services.AddUnifiedApiErrors();
        builder.Services.AddRazorPages();
        builder.Services.AddScoped<CertOwl.Services.IssuanceService>();
        builder.Services.AddScoped<CertOwl.Services.CertificateService>();
        // Cloud platform implementations come from their own libraries (R19/R20): each Add call
        // registers the vendor DI services and their platform registry entries.
        builder.Services.AddAliyunCloudPlatform();
        builder.Services.AddTencentCloudPlatform();
        builder.Services.AddHuaweiCloudPlatform();
        // Certificate issuer implementations come from their own library too (R21): both the
        // production and the staging Let's Encrypt issuers join the platform registry.
        builder.Services.AddLetsEncryptIssuers();
        builder.Services.AddScoped<CertOwl.Services.DnsCheckService>();
        builder.Services.AddScoped<CertOwl.Services.CertificateSyncService>();
        builder.Services.AddScoped<CertOwl.Services.CertificateCdnService>();
        builder.Services.AddHostedService<CertOwl.Services.CertRenewalHostedService>();
        builder.Services.AddHostedService<CertOwl.Services.DdnsHostedService>();
        builder.Services.AddSingleton<ISecretCipher, SecretCipher>();
        builder.Services.AddSingleton<CertOwl.Core.Abstractions.IIpFetcher, CertOwl.Services.UrlIpFetcher>();
        // Singleton on purpose: the rule-34 result cache must live across request scopes.
        builder.Services.AddSingleton<CertOwl.Services.IIpSourceSnapshotStore, CertOwl.Services.DbIpSourceSnapshotStore>();
        builder.Services.AddSingleton<CertOwl.Services.IpSourceService>();
        builder.Services.AddScoped<CertOwl.Services.DdnsService>();
        // R3 log retention and webhook notifications: settings and cleanup are scoped with the
        // database; the notifier is a singleton queue producer and the dispatcher its background
        // consumer, so delivery retries never block the flow that emitted an event (rule 45).
        builder.Services.AddScoped<CertOwl.Services.AppSettingService>();
        builder.Services.AddScoped<CertOwl.Services.ActivityLogCleanupService>();
        builder.Services.AddSingleton<CertOwl.Services.WebhookNotifier>();
        builder.Services.AddSingleton<CertOwl.Services.IWebhookNotifier>(sp => sp.GetRequiredService<CertOwl.Services.WebhookNotifier>());
        builder.Services.AddHostedService<CertOwl.Services.WebhookDispatcher>();
        builder.Services.AddHostedService<CertOwl.Services.LogCleanupHostedService>();

        var app = builder.Build();

        // Create/migrate the database at startup so the production SQLite schema is in place (migrations had never been run before);
        // then turn off WAL so committed data does not linger in the -wal file
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            db.Database.Migrate();
            SqliteJournalMode.UseRollbackJournal(db.Database);
        }

        // One-time migration for databases created before encrypted credential storage: encrypt any
        // secret still stored in plaintext. Resolving ISecretCipher here also makes a missing or
        // malformed Security__CredentialKey fail the startup instead of degrading silently.
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var cipher = scope.ServiceProvider.GetRequiredService<ISecretCipher>();
            var legacy = db.DnsAuthConfigs.ToList()
                .Where(c => !string.IsNullOrEmpty(c.AccessKeySecret) && !cipher.IsEncrypted(c.AccessKeySecret))
                .ToList();
            foreach (var row in legacy)
            {
                row.AccessKeySecret = cipher.Encrypt(row.AccessKeySecret);
            }
            if (legacy.Count > 0)
            {
                db.SaveChanges();
                app.Logger.LogInformation("Migrated {Count} DNS credential secret(s) from plaintext to encrypted storage.", legacy.Count);
            }
        }

        // One-time migration for the per-domain issuer selection (rule 39): domains created before
        // the issuer field existed carry an empty issuer; bind them to the implementation matching
        // the legacy global CA switch (Issuance:Staging) so upgrade does not change issuance
        // behaviour. The switch is read here and nowhere else — it is no longer a runtime item.
        using (var scope = app.Services.CreateScope())
        {
            var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            var staging = builder.Configuration.GetValue("Issuance:Staging", false);
            var target = staging ? LetsEncryptIssuerIds.Test : LetsEncryptIssuerIds.Production;
            var unbound = db.Domains.Where(d => d.Issuer == string.Empty).ToList();
            foreach (var row in unbound)
            {
                row.Issuer = target;
            }
            if (unbound.Count > 0)
            {
                db.SaveChanges();
                app.Logger.LogInformation("Bound {Count} domain(s) to issuer {Issuer} from the legacy CA switch.", unbound.Count, target);
            }
        }

        app.UseMiddleware<GlobalExceptionMiddleware>();

        // Redirect the root path to the dashboard (P2-06 1.3)
        app.MapGet("/", () => Results.Redirect("/ui/Index"));

        // /ui also points to the dashboard (P2-06 1.2)
        app.MapGet("/ui", () => Results.Redirect("/ui/Index"));

        // Local static assets (wwwroot, referenced in pages as /ui/lib/...); placed before the activity log so loading CSS/JS does not write a log entry each time
        app.UseStaticFiles(new StaticFileOptions { RequestPath = "/ui" });

        app.UseMiddleware<ActivityLogMiddleware>();
        app.UseHttpsRedirection();

        // API KEY authentication middleware (handles all authentication)
        app.UseMiddleware<ApiKeyAuthenticationMiddleware>();

        app.UseSwagger();
        app.UseSwaggerUI();

        app.UsePathBase("/ui");
        app.MapRazorPages();
        app.MapControllers();

        app.Run();
    }
}
