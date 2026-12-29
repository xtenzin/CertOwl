using System;
using System.Globalization;
using System.Linq;
using System.Net;
using System.Net.Sockets;
using System.Text.RegularExpressions;
using System.Threading;
using System.Threading.Tasks;
using CertOwl.CertsIssuers.LetsEncrypt;
using CertOwl.CloudPlatforms.HuaweiCloud;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Middleware;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CertOwl.Tests;

public class WebPageTests : System.IDisposable
{
    private readonly TestSqliteDatabase _sqlite = new();
    private readonly WebApplication _app;
    private readonly string _baseUrl;

    public WebPageTests()
    {
        var port = FindAvailablePort();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = new string[] { },
            ContentRootPath = AppContext.BaseDirectory,
            ApplicationName = "CertOwl"
        });

        builder.Configuration.AddInMemoryCollection(new System.Collections.Generic.Dictionary<string, string>
        {
            ["ApiKey:Keys"] = "your-api-key-here"
        });
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string> { ["Security:CredentialKey"] = "AAECAwQFBgcICQoLDA0ODw==" });

        builder.Services.AddDbContext<AppDbContext>(options =>
            options.UseSqlite(_sqlite.ConnString));

        builder.Services.AddControllersWithViews()
            .AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower);
        builder.Services.AddSingleton<CertOwl.Services.ISecretCipher, CertOwl.Services.SecretCipher>();
        builder.Services.AddRazorPages();
        builder.Services.AddSingleton<ILogger<ApiKeyAuthenticationMiddleware>, NullLogger<ApiKeyAuthenticationMiddleware>>();
        builder.Services.AddScoped<CertOwl.Services.IssuanceService>();
        builder.Services.AddScoped<CertOwl.Services.CertificateService>();
        builder.Services.AddRecordingWebhookNotifier();
        builder.Services.AddScoped<CertOwl.Core.Abstractions.IScmClient, CertOwl.CloudPlatforms.HuaweiCloud.HuaweiCloudScmClient>();
        builder.Services.AddScoped<CertOwl.Services.CertificateSyncService>();
        builder.Services.AddScoped<CertOwl.Core.Abstractions.ICdnClient, CertOwl.CloudPlatforms.HuaweiCloud.HuaweiCloudCdnClient>();
        builder.Services.AddScoped<CertOwl.Services.CertificateCdnService>();
        builder.Services.AddScoped<CertOwl.Core.Abstractions.IDnsProvider, DnsCheckTests.RecordingProvider>();
        builder.Services.AddLetsEncryptIssuers();
        builder.Services.AddScoped<IPlatformRegistry>(sp =>
        {
            var components = new List<IProviderComponent>
            {
                sp.GetRequiredService<IScmClient>(),
                sp.GetRequiredService<ICdnClient>(),
                sp.GetRequiredService<IDnsProvider>(),
            };
            components.AddRange(sp.GetServices<IProviderComponent>());
            return new PlatformRegistry(components);
        });
        builder.Services.AddScoped<CertOwl.Services.DnsCheckService>();

        var app = builder.Build();

        // Migrate and create the database at startup
        using (var scope = app.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            dbContext.Database.Migrate();
        }

        // Match the order in Program.cs: authentication comes before UsePathBase
        app.UseMiddleware<GlobalExceptionMiddleware>();
        app.UseMiddleware<ApiKeyAuthenticationMiddleware>();
        app.UsePathBase("/ui");
        app.MapRazorPages();
        app.MapControllers();

        _app = app;
        _baseUrl = $"http://localhost:{port}";
        app.Urls.Add(_baseUrl);
        app.StartAsync(CancellationToken.None).GetAwaiter().GetResult();
    }

    private static int FindAvailablePort()
    {
        var sock = new Socket(System.Net.Sockets.AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            sock.Bind(new System.Net.IPEndPoint(System.Net.IPAddress.Loopback, 0));
            return ((System.Net.IPEndPoint)sock.LocalEndPoint).Port;
        }
        finally { sock.Close(); }
    }

    private HttpClient CreateClient(bool withKey = true)
    {
        var client = new HttpClient { BaseAddress = new Uri(_baseUrl) };
        if (withKey)
            client.DefaultRequestHeaders.Add("X-API-Key", "your-api-key-here");
        return client;
    }

    private (int configId, int domainId, int certId) Seed()
    {
        using var scope = _app.Services.CreateScope();
        var db = scope.ServiceProvider.GetRequiredService<AppDbContext>();
        var config = new DnsAuthConfig { Name = "种子配置甲", ProviderType = "huaweicloud", AccessKeyId = "HPUAXXXX2012345678TM", AccessKeySecret = TestCredentialKey.Cipher.Encrypt("SECRET-SK-VALUE-XYZ"), Region = "cn-north-4" };
        db.DnsAuthConfigs.Add(config);
        db.SaveChanges();
        var domain = new Domain { Name = "*.web-test.example.org", Type = "Wildcard", DnsAuthConfigId = config.Id, Status = "Issued" };
        db.Domains.Add(domain);
        db.SaveChanges();
        var cert = new Certificate
        {
            DomainId = domain.Id,
            DomainName = domain.Name,
            Type = "Wildcard",
            Issuer = "Let's Encrypt",
            CertPath = "/data/certs/web-test.example.org",
            FullchainPem = "-----BEGIN CERTIFICATE-----\nFAKECERT\n-----END CERTIFICATE-----\n",
            KeyPem = "-----BEGIN EC PRIVATE KEY-----\nFAKEPRIVATEKEY\n-----END EC PRIVATE KEY-----\n",
            IssuedAt = DateTime.UtcNow,
            ExpiresAt = DateTime.UtcNow.AddDays(90),
            Status = "Issued"
        };
        db.Certificates.Add(cert);
        db.SaveChanges();
        return (config.Id, domain.Id, cert.Id);
    }

    public void Dispose()
    {
        _sqlite.Dispose();
        try { _app?.StopAsync(CancellationToken.None).GetAwaiter().GetResult(); } catch { }
    }

    // Every page opens without an API KEY (empty shell) and loads the shared script api.js
    [Theory]
    [InlineData("/ui/Index")]
    [InlineData("/ui/Domains")]
    [InlineData("/ui/Domains/Create")]
    [InlineData("/ui/Domains/Edit?id=1")]
    [InlineData("/ui/Domains/Delete?id=1")]
    [InlineData("/ui/Certificates")]
    [InlineData("/ui/DnsAuthConfigs")]
    [InlineData("/ui/DnsAuthConfigs/Create")]
    [InlineData("/ui/DnsAuthConfigs/Edit?id=1")]
    [InlineData("/ui/DnsAuthConfigs/Delete?id=1")]
    [InlineData("/ui/Ddns")]
    [InlineData("/ui/Ddns/Create")]
    [InlineData("/ui/Ddns/Edit?id=1")]
    [InlineData("/ui/Ddns/Delete?id=1")]
    [InlineData("/ui/IpSources")]
    [InlineData("/ui/IpSources/Create")]
    [InlineData("/ui/IpSources/Edit?id=1")]
    [InlineData("/ui/IpSources/Delete?id=1")]
    [InlineData("/ui/ActivityLogs")]
    [InlineData("/ui/login")]
    public async Task GET_Page_WithoutKey_Returns200AndLoadsApiJs(string path)
    {
        var resp = await CreateClient(withKey: false).GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Contains("/ui/js/api.js", await resp.Content.ReadAsStringAsync());
    }

    // Core constraint: page HTML carries no business data, even with an API KEY; data comes only through the API
    [Theory]
    [InlineData("/ui/Index")]
    [InlineData("/ui/Domains")]
    [InlineData("/ui/Domains/Create")]
    [InlineData("/ui/Domains/Edit?id={domain}")]
    [InlineData("/ui/Domains/Delete?id={domain}")]
    [InlineData("/ui/Certificates")]
    [InlineData("/ui/DnsAuthConfigs")]
    [InlineData("/ui/DnsAuthConfigs/Edit?id={config}")]
    [InlineData("/ui/DnsAuthConfigs/Delete?id={config}")]
    [InlineData("/ui/Ddns")]
    [InlineData("/ui/Ddns/Create")]
    [InlineData("/ui/IpSources")]
    [InlineData("/ui/IpSources/Create")]
    [InlineData("/ui/ActivityLogs")]
    public async Task GET_Page_ContainsNoBusinessData(string pathTemplate)
    {
        var (configId, domainId, _) = Seed();
        var path = pathTemplate.Replace("{domain}", domainId.ToString()).Replace("{config}", configId.ToString());
        foreach (var withKey in new[] { false, true })
        {
            var html = WebUtility.HtmlDecode(await (await CreateClient(withKey).GetAsync(path)).Content.ReadAsStringAsync());
            Assert.DoesNotContain("web-test.example.org", html);
            Assert.DoesNotContain("种子配置甲", html);
            Assert.DoesNotContain("HPUA", html);
            Assert.DoesNotContain("SECRET-SK-VALUE-XYZ", html);
            Assert.DoesNotContain("FAKECERT", html);
            Assert.DoesNotContain("FAKEPRIVATEKEY", html);
        }
    }

    // Top navigation: the current section is highlighted (subpages map to their section); only one item is active
    [Theory]
    [InlineData("/ui/Index", "/ui/Index")]
    [InlineData("/ui/Domains", "/ui/Domains")]
    [InlineData("/ui/Domains/Create", "/ui/Domains")]
    [InlineData("/ui/Domains/Edit?id=1", "/ui/Domains")]
    [InlineData("/ui/Certificates", "/ui/Certificates")]
    [InlineData("/ui/DnsAuthConfigs", "/ui/DnsAuthConfigs")]
    [InlineData("/ui/Ddns", "/ui/Ddns")]
    [InlineData("/ui/Ddns/Edit?id=1", "/ui/Ddns")]
    [InlineData("/ui/IpSources", "/ui/IpSources")]
    [InlineData("/ui/IpSources/Create", "/ui/IpSources")]
    [InlineData("/ui/ActivityLogs", "/ui/ActivityLogs")]
    public async Task GET_Page_HighlightsCurrentNav(string path, string activeHref)
    {
        var html = await (await CreateClient().GetAsync(path)).Content.ReadAsStringAsync();
        Assert.Contains($"class=\"nav-link active\" href=\"{activeHref}\"", html);
        Assert.Single(System.Text.RegularExpressions.Regex.Matches(html, "class=\"nav-link active\""));
    }

    // The layout checks the API KEY before rendering and redirects to login when missing; re-login clears the KEY
    [Fact]
    public async Task GET_Layout_RequiresLoginAndLogoutClearsKey()
    {
        var html = await (await CreateClient(withKey: false).GetAsync("/ui/Index")).Content.ReadAsStringAsync();
        Assert.Contains("CertOwl.requireLogin()", html);
        Assert.Contains("CertOwl.logout()", html);
    }

    // api.js: the KEY lives in sessionStorage, requests carry X-API-Key, and 401 clears the KEY back to login.
    // The language preference may use localStorage; the API KEY itself must never touch it.
    [Fact]
    public void ApiJs_UsesSessionStorageAndSendsKey()
    {
        var dir = new System.IO.DirectoryInfo(AppContext.BaseDirectory);
        while (dir != null && !System.IO.File.Exists(System.IO.Path.Combine(dir.FullName, "CertOwl.slnx")))
            dir = dir.Parent;
        Assert.NotNull(dir);
        var js = System.IO.File.ReadAllText(System.IO.Path.Combine(dir!.FullName, "src", "CertOwl", "wwwroot", "js", "api.js"));
        Assert.Contains("sessionStorage", js);
        Assert.DoesNotContain("localStorage.getItem(KEY_NAME)", js);
        Assert.DoesNotContain("localStorage.setItem(KEY_NAME)", js);
        Assert.Contains("'X-API-Key'", js);
        Assert.Contains("resp.status === 401", js);
    }

    // The login page no longer posts the form to the server; POST /ui/login no longer exists
    [Fact]
    public async Task POST_Login_NoLongerHandledByServer()
    {
        var resp = await CreateClient(withKey: false).PostAsync("/ui/login",
            new FormUrlEncodedContent(new System.Collections.Generic.Dictionary<string, string> { { "apiKey", "your-api-key-here" } }));
        Assert.NotEqual(HttpStatusCode.OK, resp.StatusCode);
        Assert.NotEqual(HttpStatusCode.Found, resp.StatusCode);
    }

    // Every API the UI uses returns 401 without a KEY
    [Theory]
    [InlineData("GET", "/v1/api/dashboard")]
    [InlineData("GET", "/v1/api/dns-providers")]
    [InlineData("GET", "/v1/api/domains")]
    [InlineData("GET", "/v1/api/certificates")]
    [InlineData("GET", "/v1/api/certificates/1")]
    [InlineData("GET", "/v1/api/certificates/1/download")]
    [InlineData("GET", "/v1/api/dns-auth-configs")]
    [InlineData("GET", "/v1/api/activity-logs")]
    [InlineData("POST", "/v1/api/domains/1/test")]
    [InlineData("POST", "/v1/api/dns-auth-configs/1/test")]
    [InlineData("POST", "/v1/api/domains/1/issue")]
    [InlineData("POST", "/v1/api/certificates/1/renew")]
    [InlineData("GET", "/ui/v1/api/certificates/1")]
    public async Task Api_WithoutKey_Returns401(string method, string path)
    {
        Seed();
        var resp = await CreateClient(withKey: false).SendAsync(new HttpRequestMessage(new HttpMethod(method), path));
        Assert.Equal(HttpStatusCode.Unauthorized, resp.StatusCode);
    }

    // Dashboard statistics API
    [Fact]
    public async Task GET_DashboardApi_ReturnsCounts()
    {
        Seed();
        var json = await CreateClient().GetStringAsync("/v1/api/dashboard");
        using var doc = System.Text.Json.JsonDocument.Parse(json);
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal(1, data.GetProperty("total_domains").GetInt32());
        Assert.Equal(1, data.GetProperty("issued_certs").GetInt32());
        Assert.Equal(0, data.GetProperty("pending_certs").GetInt32());
    }

    // DNS providers list API
    [Fact]
    public async Task GET_DnsProvidersApi_ListsRegistry()
    {
        var json = Regex.Unescape(await CreateClient().GetStringAsync("/v1/api/dns-providers"));
        Assert.Contains("\"name\":\"huaweicloud\"", json);
        Assert.Contains("\"display_name\":\"Huawei Cloud\"", json);
    }

    // Certificate download API: the ZIP holds a deployable ssl/{domain}/ directory (5 files); the wildcard * stays out of paths and names
    [Fact]
    public async Task GET_CertificateDownloadApi_ReturnsZip()
    {
        var (_, _, certId) = Seed();
        var resp = await CreateClient().GetAsync($"/v1/api/certificates/{certId}/download");
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        Assert.Equal("application/zip", resp.Content.Headers.ContentType?.MediaType);
        Assert.DoesNotContain("*", resp.Content.Headers.ContentDisposition?.FileName ?? "");

        using var zip = new System.IO.Compression.ZipArchive(await resp.Content.ReadAsStreamAsync());
        var dir = "ssl/web-test.example.org/";
        Assert.Equal(new[] { dir + "README.md", dir + "README_zh-CN.md", dir + "fullchain.pem", dir + "key.pem", dir + "ssl.conf" },
            zip.Entries.Select(e => e.FullName).OrderBy(n => n, StringComparer.Ordinal).ToArray());

        using (var reader = new System.IO.StreamReader(zip.GetEntry(dir + "ssl.conf")!.Open()))
        {
            var conf = await reader.ReadToEndAsync();
            Assert.Contains("ssl_certificate     /etc/nginx/ssl/web-test.example.org/fullchain.pem;", conf);
            Assert.Contains("ssl_certificate_key /etc/nginx/ssl/web-test.example.org/key.pem;", conf);
            Assert.Contains("include /etc/nginx/ssl/web-test.example.org/ssl.conf;", conf);
            Assert.DoesNotContain("server {", conf);
        }
        using (var reader = new System.IO.StreamReader(zip.GetEntry(dir + "README.md")!.Open()))
        {
            var readme = await reader.ReadToEndAsync();
            Assert.Contains("/etc/nginx/", readme);
            Assert.Contains("fullchain.pem", readme);
            Assert.Contains("key.pem", readme);
            Assert.Contains("ssl.conf", readme);
            // The English README stays English; the Chinese copy ships as README_zh-CN.md.
            Assert.DoesNotContain("部署步骤", readme);
        }
        using (var reader = new System.IO.StreamReader(zip.GetEntry(dir + "README_zh-CN.md")!.Open()))
        {
            var readmeZh = await reader.ReadToEndAsync();
            Assert.Contains("证书包", readmeZh);
            Assert.Contains("部署步骤", readmeZh);
            Assert.Contains("/etc/nginx/", readmeZh);
            Assert.Contains("fullchain.pem", readmeZh);
        }
        using (var reader = new System.IO.StreamReader(zip.GetEntry(dir + "fullchain.pem")!.Open()))
            Assert.StartsWith("-----BEGIN CERTIFICATE-----", await reader.ReadToEndAsync());
    }

    [Fact]
    public async Task GET_CertificateDownloadApi_NotFound_Returns404()
    {
        var resp = await CreateClient().GetAsync("/v1/api/certificates/99999/download");
        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
    }

    // DNS test API: returns the provider's per-step report; status is a lowercase string, steps carry business codes
    [Theory]
    [InlineData("dns-auth-configs", "CHECK.CREDENTIAL", "STEP.AK_AUTH")]
    [InlineData("domains", "STEP.ZONE_FIND", "STEP.TXT_ADD")]
    public async Task POST_TestApi_ReturnsStepReport(string resource, string expectedStep, string expectedText)
    {
        var (configId, domainId, _) = Seed();
        var id = resource == "domains" ? domainId : configId;
        var resp = await CreateClient().PostAsync($"/v1/api/{resource}/{id}/test", null);
        Assert.Equal(HttpStatusCode.OK, resp.StatusCode);
        var json = Regex.Unescape(await resp.Content.ReadAsStringAsync());
        Assert.Contains("\"success\":true", json);
        Assert.Contains("\"status\":\"passed\"", json);
        Assert.Contains(expectedStep, json);
        Assert.Contains(expectedText, json);
    }

    [Theory]
    [InlineData("dnsauthconfigs")]
    [InlineData("domains")]
    public async Task POST_TestApi_NotFound_Returns404(string resource)
    {
        var resp = await CreateClient().PostAsync($"/v1/api/{resource}/99999/test", null);
        Assert.Equal(HttpStatusCode.NotFound, resp.StatusCode);
    }

    // The domains API supports a contact email (previously only settable via the page)
    [Fact]
    public async Task Domains_Api_RoundTripsContactEmail()
    {
        var (configId, _, _) = Seed();
        var client = CreateClient();
        var create = await client.PostAsync("/v1/api/domains", new StringContent(
            "{\"name\":\"mail.example.org\",\"type\":\"Single\",\"dns_auth_config_id\":" + configId + ",\"contact_email\":\" ops@example.org \"}",
            System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.Created, create.StatusCode);
        using var doc = System.Text.Json.JsonDocument.Parse(await create.Content.ReadAsStringAsync());
        var data = doc.RootElement.GetProperty("data");
        Assert.Equal("ops@example.org", data.GetProperty("contact_email").GetString());

        var id = data.GetProperty("id").GetInt32();
        var update = await client.PutAsync($"/v1/api/domains/{id}", new StringContent(
            "{\"name\":\"mail.example.org\",\"type\":\"Single\",\"dns_auth_config_id\":" + configId + ",\"contact_email\":\"\"}",
            System.Text.Encoding.UTF8, "application/json"));
        Assert.Equal(HttpStatusCode.OK, update.StatusCode);
        Assert.Contains("\"contact_email\":null", await update.Content.ReadAsStringAsync());
    }
}

