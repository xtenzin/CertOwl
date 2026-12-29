using System;
using System.Collections.Generic;
using System.IO;
using System.Net;
using System.Net.Sockets;
using System.Text;
using System.Text.Json;
using System.Threading;
using System.Threading.Tasks;
using CertOwl.Core.Models;
using CertOwl.Middleware;
using Microsoft.AspNetCore.Builder;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Hosting;
using Microsoft.Extensions.Logging;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CertOwl.Tests;

public class ApiKeyAuthenticationMiddlewareTests : IDisposable
{
    private readonly WebApplication _app;
    private readonly HttpClient _client;
    private readonly string _baseUrl;

    public ApiKeyAuthenticationMiddlewareTests()
    {
        var port = FindAvailablePort();
        var builder = WebApplication.CreateBuilder(new WebApplicationOptions
        {
            Args = new string[] { },
            ContentRootPath = AppContext.BaseDirectory,
            ApplicationName = "CertOwl.Tests"
        });

        // Override ApiKey config
        builder.Configuration.AddInMemoryCollection(new Dictionary<string, string>
        {
            ["ApiKey:Keys"] = "valid-key"
        });

        builder.Services.AddSingleton<ILogger<ApiKeyAuthenticationMiddleware>, NullLogger<ApiKeyAuthenticationMiddleware>>();

        var app = builder.Build();
        app.UseMiddleware<ApiKeyAuthenticationMiddleware>();
        app.Run(async context =>
        {
            context.Response.StatusCode = 200;
            context.Response.ContentType = "application/json";
            var json = JsonSerializer.Serialize(new { code = 200, message = "OK", data = (object)null });
            await context.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(json));
        });

        _app = app;
        _baseUrl = $"http://localhost:{port}/";
        app.Urls.Add(_baseUrl);
        app.StartAsync(CancellationToken.None).GetAwaiter().GetResult();

        _client = new HttpClient { BaseAddress = new Uri(_baseUrl) };
    }

    private static int FindAvailablePort()
    {
        var sock = new Socket(System.Net.Sockets.AddressFamily.InterNetwork, SocketType.Stream, ProtocolType.Tcp);
        try
        {
            sock.Bind(new IPEndPoint(IPAddress.Loopback, 0));
            return ((IPEndPoint)sock.LocalEndPoint).Port;
        }
        finally { sock.Close(); }
    }

    public void Dispose()
    {
        _client?.Dispose();
        try { _app?.StopAsync(CancellationToken.None).GetAwaiter().GetResult(); } catch { }
    }

    [Fact]
    public async Task ValidApiKey_PassesRequest()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/v1/api/Certificates");
        request.Headers.Add("X-API-Key", "valid-key");
        var response = await _client.SendAsync(request);
        Assert.NotEqual(401, (int)response.StatusCode);
    }

    [Fact]
    public async Task InvalidApiKey_Returns401()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/v1/api/Certificates");
        request.Headers.Add("X-API-Key", "invalid-key");
        var response = await _client.SendAsync(request);
        Assert.Equal(401, (int)response.StatusCode);
        var json = await response.Content.ReadAsStringAsync();
        using var doc = JsonDocument.Parse(json);
        var code = doc.RootElement.GetProperty("code").GetInt32();
        Assert.Equal(401, code);
    }

    [Fact]
    public async Task MissingApiKey_Returns401()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/v1/api/Certificates");
        var response = await _client.SendAsync(request);
        Assert.Equal(401, (int)response.StatusCode);
    }

    // Regression: UsePathBase("/ui") strips the /ui prefix before routing, so adding a /ui prefix must not bypass authentication
    [Theory]
    [InlineData("/ui/v1/api/Certificates")]
    [InlineData("/UI/v1/api/Certificates")]
    [InlineData("/V1/API/Certificates")]
    public async Task PrefixedOrCasedApiPath_WithoutKey_Returns401(string path)
    {
        var response = await _client.GetAsync(path);
        Assert.Equal(401, (int)response.StatusCode);
    }

    // The page itself carries no data, so it does not need an API KEY
    [Theory]
    [InlineData("/ui/Index")]
    [InlineData("/ui/login")]
    public async Task UiPage_WithoutKey_PassesRequest(string path)
    {
        var response = await _client.GetAsync(path);
        Assert.Equal(200, (int)response.StatusCode);
    }

    [Fact]
    public async Task ValidBearerToken_PassesRequest()
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/v1/api/Certificates");
        request.Headers.Add("Authorization", "Bearer valid-key");
        var response = await _client.SendAsync(request);
        Assert.NotEqual(401, (int)response.StatusCode);
    }
}
