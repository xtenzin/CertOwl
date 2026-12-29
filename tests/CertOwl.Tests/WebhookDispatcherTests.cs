using System.Net;
using System.Net.Sockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using CertOwl.Core.Models;
using CertOwl.Data;
using CertOwl.Services;
using Microsoft.EntityFrameworkCore;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using Xunit;

namespace CertOwl.Tests;

/// <summary>
/// R3 (rule 44, rule 45, CI15-010): the dispatcher pushes to every subscribing config, signs each
/// attempt with the HMAC-SHA256 of "<timestamp>.<body>", retries at the 1/5/15-minute schedule and
/// lands exactly one activity log entry when the last retry still fails. A local HttpListener plays
/// the receiving end, so the real payload bytes and headers are asserted.
/// </summary>
public class WebhookDispatcherTests : IDisposable
{
    private readonly TestSqliteDatabase _sqlite = new();
    private readonly DbContextOptions<AppDbContext> _options;
    private readonly ServiceProvider _provider;
    private readonly HttpListener _listener = new();
    private readonly List<(string Body, string Timestamp, string Signature)> _received = new();
    private readonly List<TimeSpan> _delays = new();
    private readonly Queue<int> _responses = new();
    private readonly CancellationTokenSource _cts = new();
    private WebhookNotifier _notifier = null!;
    private string _prefix = null!;
    private WebhookDispatcher? _dispatcher;
    private Task? _listenerTask;

    public WebhookDispatcherTests()
    {
        _options = new DbContextOptionsBuilder<AppDbContext>().UseSqlite(_sqlite.ConnString).Options;
        using (var db = new AppDbContext(_options)) db.Database.EnsureCreated();
        var services = new ServiceCollection();
        services.AddLogging();
        services.AddDbContext<AppDbContext>(o => o.UseSqlite(_sqlite.ConnString));
        _provider = services.BuildServiceProvider();

        var port = FindAvailablePort();
        _listener.Prefixes.Add($"http://127.0.0.1:{port}/");
        _listener.Start();
        _prefix = _listener.Prefixes.First();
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

    private async Task RunListenerAsync()
    {
        while (!_cts.IsCancellationRequested)
        {
            HttpListenerContext context;
            try { context = await _listener.GetContextAsync(); }
            catch { return; } // the listener closes during shutdown

            var body = await new StreamReader(context.Request.InputStream, Encoding.UTF8).ReadToEndAsync();
            lock (_received)
            {
                // An unsigned config sends no X-CertOwl-* headers; a missing key reads as null.
                _received.Add((body,
                    context.Request.Headers["X-CertOwl-Timestamp"]?.ToString() ?? "",
                    context.Request.Headers["X-CertOwl-Signature"]?.ToString() ?? ""));
            }
            int status;
            lock (_responses) status = _responses.Count > 0 ? _responses.Dequeue() : 200;
            context.Response.StatusCode = status;
            context.Response.Close();
        }
    }

    private void StartDispatcher()
    {
        _listenerTask = Task.Run(RunListenerAsync);
        _notifier = new WebhookNotifier(_provider.GetRequiredService<IServiceScopeFactory>(), NullLogger<WebhookNotifier>.Instance);
        // The injected delay records the retry schedule and completes instantly.
        _dispatcher = new WebhookDispatcher(
            _provider.GetRequiredService<IServiceScopeFactory>(), _notifier, TestCredentialKey.Cipher,
            NullLogger<WebhookDispatcher>.Instance,
            (delay, ct) => { lock (_delays) _delays.Add(delay); return Task.CompletedTask; });
        _ = _dispatcher.StartAsync(_cts.Token);
    }

    private async Task SeedConfigAsync(string secret, string events = "")
    {
        using var db = new AppDbContext(_options);
        db.WebhookConfigs.Add(new WebhookConfig
        {
            Name = "hook",
            Url = _prefix + "hook",
            Events = events,
            Secret = string.IsNullOrEmpty(secret) ? string.Empty : TestCredentialKey.Cipher.Encrypt(secret),
            Enabled = true,
        });
        await db.SaveChangesAsync();
    }

    private async Task WaitForReceivedAsync(int count)
    {
        var deadline = DateTime.UtcNow.AddSeconds(20);
        while (DateTime.UtcNow < deadline)
        {
            lock (_received) { if (_received.Count >= count) return; }
            await Task.Delay(50);
        }
        lock (_received) Assert.True(_received.Count >= count, $"only {_received.Count} webhook request(s) arrived");
    }

    [Fact]
    public async Task Push_Success_SendsSignedPayloadInWireForm()
    {
        await SeedConfigAsync("s3cret");
        StartDispatcher();
        _notifier.NotifyDdnsUpdated(7, "x.example.com", "9.8.7.6");
        await WaitForReceivedAsync(1);

        var (body, timestamp, signature) = _received[0];
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        Assert.Equal("DDNS_UPDATED", root.GetProperty("event").GetString()); // rule 46 wire name
        Assert.True(root.TryGetProperty("occurred_at", out _));
        var data = root.GetProperty("data");
        Assert.Equal("ddns_record", data.GetProperty("target_type").GetString());
        Assert.Equal(7, data.GetProperty("target_id").GetInt32());
        Assert.Equal("x.example.com", data.GetProperty("domain").GetString());
        Assert.Equal("9.8.7.6", data.GetProperty("ip").GetString());

        // Rule 44: X-CertOwl-Signature is the base64 HMAC-SHA256 of "<timestamp>.<body>".
        Assert.False(string.IsNullOrEmpty(timestamp));
        Assert.False(string.IsNullOrEmpty(signature));
        using var hmac = new HMACSHA256(Encoding.UTF8.GetBytes("s3cret"));
        var expected = Convert.ToBase64String(hmac.ComputeHash(Encoding.UTF8.GetBytes(timestamp + "." + body)));
        Assert.Equal(expected, signature);

        Assert.Empty(_delays); // a success is never retried
        using var db = new AppDbContext(_options);
        Assert.Empty(await db.ActivityLogs.ToListAsync()); // only final failures land in the log
    }

    [Fact]
    public async Task Push_FailsThenSucceeds_RetriesOnScheduleWithoutLog()
    {
        lock (_responses) { _responses.Enqueue(500); _responses.Enqueue(500); }
        await SeedConfigAsync(""); // unsigned: the empty secret passes through decryption untouched
        StartDispatcher();
        _notifier.NotifyCertIssued(3, "y.example.com");
        await WaitForReceivedAsync(3);
        await Task.Delay(300); // room for a hypothetical extra attempt to show up in the assertions
        Assert.Equal(new[] { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5) }, _delays);
        using var db = new AppDbContext(_options);
        Assert.Empty(await db.ActivityLogs.ToListAsync());
    }

    [Fact]
    public async Task Push_AlwaysFails_RetriesThreeTimes_ThenLogsOneEntry()
    {
        lock (_responses) { for (var i = 0; i < 4; i++) _responses.Enqueue(500); }
        await SeedConfigAsync("s3cret");
        StartDispatcher();
        _notifier.NotifyDdnsUpdateFailed(9, "z.example.com", "1.1.1.1");
        await WaitForReceivedAsync(4);

        Assert.Equal(new[] { TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(15) }, _delays);

        // Rule 45: exactly one activity log entry, on the event's own target.
        Core.Models.ActivityLog? log = null;
        var deadline = DateTime.UtcNow.AddSeconds(10);
        while (DateTime.UtcNow < deadline)
        {
            using var db = new AppDbContext(_options);
            log = await db.ActivityLogs.SingleOrDefaultAsync(l => l.ActionType == "WebhookPush");
            if (log != null) break;
            await Task.Delay(50);
        }
        Assert.NotNull(log);
        Assert.Equal("ddns_record", log!.TargetType);
        Assert.Equal(9, log.TargetId);
        Assert.Equal("Failure", log.Result);
        Assert.Contains("DDNS_UPDATE_FAILED", log.Detail);
        Assert.Contains("http://127.0.0.1", log.Detail);
    }

    [Fact]
    public async Task Push_ConfigNotSubscribed_ReceivesNothing()
    {
        await SeedConfigAsync("", "[\"CERT_ISSUED\"]");
        StartDispatcher();
        _notifier.NotifyDdnsUpdated(5, "w.example.com", "2.2.2.2");
        await Task.Delay(750); // no request may arrive; a short wait keeps the suite quick
        Assert.Empty(_received);
        Assert.Empty(_delays);
    }

    public void Dispose()
    {
        try { _cts.Cancel(); } catch { /* already cancelled */ }
        try { _dispatcher?.StopAsync(CancellationToken.None).Wait(2000); } catch { /* best effort */ }
        try { _listener.Close(); } catch { /* already closed */ }
        try { _listenerTask?.Wait(2000); } catch { /* the listener task ends with the cancellation */ }
        _provider.Dispose();
        _sqlite.Dispose();
    }
}
