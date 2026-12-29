using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CertOwl.CloudPlatforms.HuaweiCloud;
using CertOwl.Core.Abstractions;
using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Middleware;
using CertOwl.Services;
using Microsoft.AspNetCore.Builder;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CertOwl.Tests;

public class CertificatesControllerTests : System.IDisposable
{
    private readonly TestSqliteDatabase _sqlite = new();
    private readonly WebApplication _app;
    private readonly string _baseUrl;

    public CertificatesControllerTests()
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

        builder.Services.AddControllers()
            .AddJsonOptions(o => o.JsonSerializerOptions.PropertyNamingPolicy = System.Text.Json.JsonNamingPolicy.SnakeCaseLower);
        builder.Services.AddUnifiedApiErrors();
        builder.Services.AddSingleton<ISecretCipher, SecretCipher>();
        builder.Services.AddRazorPages();
        builder.Services.AddSingleton<ILogger<ApiKeyAuthenticationMiddleware>, NullLogger<ApiKeyAuthenticationMiddleware>>();
        builder.Services.AddScoped<CertOwl.Core.Abstractions.IIssuer, CertOwl.Services.CertesIssuer>();
        builder.Services.AddScoped<CertOwl.Services.IssuanceService>();
        builder.Services.AddScoped<CertOwl.Services.CertificateService>();
        builder.Services.AddScoped<CertOwl.Core.Abstractions.IScmClient, CertOwl.CloudPlatforms.HuaweiCloud.HuaweiCloudScmClient>();
        builder.Services.AddScoped<CertOwl.Services.CertificateSyncService>();
        builder.Services.AddScoped<CertOwl.Core.Abstractions.ICdnClient, CertOwl.CloudPlatforms.HuaweiCloud.HuaweiCloudCdnClient>();
        builder.Services.AddScoped<IPlatformRegistry>(sp => new PlatformRegistry(new IProviderComponent[] {
            sp.GetRequiredService<IScmClient>(),
            sp.GetRequiredService<ICdnClient>(),
        }));
        builder.Services.AddScoped<CertOwl.Services.CertificateCdnService>();

        var app = builder.Build();

        // Migrate and create the database on startup
        using (var scope = app.Services.CreateScope())
        {
            var dbContext = scope.ServiceProvider.GetRequiredService<AppDbContext>();
            dbContext.Database.Migrate();
        }

        app.UseMiddleware<ApiKeyAuthenticationMiddleware>();
        app.MapRazorPages();
        app.MapControllers();

        _app = app;
        _baseUrl = $"http://localhost:{port}/";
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

    private HttpClient CreateClient(string apiKey = "your-api-key-here")
    {
        var client = new HttpClient { BaseAddress = new Uri(_baseUrl) };
        client.DefaultRequestHeaders.Add("X-API-Key", apiKey);
        return client;
    }

    public void Dispose()
    {
        _sqlite.Dispose();
        try { _app?.StopAsync(CancellationToken.None).GetAwaiter().GetResult(); } catch { }
    }

    [Fact]
    public async Task GET_List_Returns200()
    {
        var response = await CreateClient().GetAsync("/v1/api/Certificates");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GET_List_WithDomainFilter_Returns200()
    {
        var response = await CreateClient().GetAsync("/v1/api/Certificates?domain_id=1");
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
    }

    [Fact]
    public async Task GET_GetById_NotFound_Returns404()
    {
        var response = await CreateClient().GetAsync("/v1/api/Certificates/99999");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }

    [Fact]
    public async Task DELETE_NotFound_Returns404()
    {
        var response = await CreateClient().DeleteAsync("/v1/api/Certificates/99999");
        Assert.Equal(HttpStatusCode.NotFound, response.StatusCode);
    }
}
