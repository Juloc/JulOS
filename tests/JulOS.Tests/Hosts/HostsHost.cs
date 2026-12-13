using Base.Data;
using Base.Service;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using JulOS.Hosts;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.AspNetCore.Builder;

namespace JulOS.Tests.Hosts;

/// <summary>
/// The app in memory with two made-up people (Alice and Bob) with real sessions, the helpers that do what a person does at the pages of the machines (a get, a post as the page's own form sends it) and what an agent does at the doors (the enrolment, the WebSocket link with its hello).
/// The folder of agent files is a made-up one (three small files), so the version of "the file this server ships" is known. Nobody here is real (SEC-06).
/// </summary>
internal sealed class HostsHost : IAsyncDisposable
{
    public const string ShippedVersion = "0.9.0";

    /// <summary>A request that carries this header comes from that address (the test server knows none; without the header every request has the one made-up address of <see cref="AppKit"/>).</summary>
    public const string RemoteHeader = "X-Test-Remote";

    private sealed class RemoteFilter : Microsoft.AspNetCore.Hosting.IStartupFilter
    {
        public Action<IApplicationBuilder> Configure(Action<IApplicationBuilder> next) => app =>
        {
            app.Use((ctx, n) => { if (ctx.Request.Headers[RemoteHeader].ToString() is { Length: > 0 } ip) ctx.Connection.RemoteIpAddress = IPAddress.Parse(ip); return n(ctx); });
            next(app);
        };
    }

    public AppKit Kit { get; private set; } = null!;
    public ManualTime Clock { get; } = new(DateTimeOffset.Parse("2026-12-07T10:00:00Z"));
    public (Guid Id, string Token) Alice { get; private set; }
    public (Guid Id, string Token) Bob { get; private set; }
    public string Files { get; private set; } = "";

    public sealed record R(HttpStatusCode Status, string Html, string? Location);

    public static async Task<HostsHost> StartAsync()
    {
        var h = new HostsHost();
        h.Files = Path.Combine(Path.GetTempPath(), "julos-agent-files-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(h.Files);
        await File.WriteAllTextAsync(Path.Combine(h.Files, "julos-agent.py"), $"# a made-up agent\nAGENT_VERSION = \"{ShippedVersion}\"\n");
        await File.WriteAllTextAsync(Path.Combine(h.Files, "install-agent.sh"), "#!/bin/sh\necho made-up installer\n");
        h.Kit = await AppKit.StartAsync(background: false, clock: h.Clock, services: s => { s.AddSingleton(new AgentRelease(h.Files)); s.AddTransient<Microsoft.AspNetCore.Hosting.IStartupFilter, RemoteFilter>(); });
        h.Alice = await h.Kit.AddPersonAsync("test-alice", "member");
        h.Bob = await h.Kit.AddPersonAsync("test-bob", "member");
        return h;
    }

    public async Task<long> CountAsync(string table, Guid? user = null) =>
        user is null ? (await Kit.Data.ScalarAsync<long>($"select count(*) from {table}", CancellationToken.None))! : (await Kit.Data.ScalarAsync<long>($"select count(*) from {table} where user_id = $1", CancellationToken.None, user.Value))!;

    public async Task<Guid> AddHostAsync(Guid user, string name) =>
        (await Kit.Data.ScalarAsync<Guid>("insert into hosts (user_id, name) values ($1, $2) returning id", CancellationToken.None, user, name))!;

    /// <summary>An agent row as enrolment would have made it, with the token it answers to (the hash only goes into the table).</summary>
    public async Task<string> AddAgentAsync(Guid user, Guid host, string version = "0.7.0", string platform = "linux", string role = AgentRoute.Host, bool legacy = false)
    {
        var token = AgentCredentials.NewToken();
        await Kit.Data.ExecAsync("insert into agents (host_id, user_id, token_hash, created_at, last_seen, version, platform, role, legacy) values ($1, $2, $3, $4, $4, $5, $6, $7, $8)", CancellationToken.None, host, user, AgentCredentials.HashToken(token), Clock.GetUtcNow(), version, platform, role, legacy);
        return token;
    }

    /// <summary>An open enrolment code of that role, as the app would have made it (its hash only goes into the table); the code itself comes back.</summary>
    public async Task<string> AddCodeAsync(Guid user, Guid host, string role)
    {
        var code = AgentCredentials.NewCode();
        await Kit.Data.ExecAsync("insert into agent_codes (code_hash, host_id, user_id, expires_at, role) values ($1, $2, $3, $4, $5)", CancellationToken.None, AgentCredentials.HashCode(code), host, user, Clock.GetUtcNow() + HostStore.CodeLifetime, role);
        return code;
    }

    private static string Cookie(string token) => Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: false) + "=" + token;

    public async Task<R> GetAsync(string path, (Guid Id, string Token)? who)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (who is { } w) request.Headers.Add("Cookie", Cookie(w.Token));
        request.Headers.Add("Accept-Language", "en");
        return await SendAsync(request);
    }

    /// <summary>A post as a page's own form sends it (Origin of this host, the header X-Base).</summary>
    public async Task<R> PostAsync(string path, (Guid Id, string Token)? who, params (string, string)[] fields)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))) };
        if (who is { } w) request.Headers.Add("Cookie", Cookie(w.Token));
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("X-Base", "1");
        request.Headers.Add("Accept-Language", "en");
        return await SendAsync(request);
    }

    private async Task<R> SendAsync(HttpRequestMessage request)
    {
        using var response = await Kit.Client.SendAsync(request);
        return new(response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.Location?.OriginalString);
    }

    /// <summary>An agent's own request at the enrolment door: no cookie, no Origin, no header of a browser.</summary>
    public async Task<(HttpStatusCode Status, JsonElement Body)> EnrolAsync(string code, string version = "0.7.1", string platform = "linux", string? from = null)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, HostPaths.Enroll) { Content = new StringContent(JsonSerializer.Serialize(new { code, version, platform, hostname = "test-machine", os = "Test OS" }), Encoding.UTF8, "application/json") };
        if (from is not null) request.Headers.Add(RemoteHeader, from);
        using var response = await Kit.Client.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        return (response.StatusCode, raw.Length > 0 ? JsonDocument.Parse(raw).RootElement.Clone() : default);
    }

    /// <summary>The code a page made, as shown on its answer.</summary>
    public static string CodeIn(string html) => System.Text.RegularExpressions.Regex.Match(html, "[A-Z2-7]{5}-[A-Z2-7]{5}").Value;

    /// <summary>The WebSocket link of an agent with its token in the header; throws when the server does not upgrade it.</summary>
    public async Task<WebSocket> ConnectAsync(string token)
    {
        var client = Kit.App.GetTestServer().CreateWebSocketClient();
        client.ConfigureRequest = r => r.Headers["Authorization"] = "Bearer " + token;
        return await client.ConnectAsync(new Uri("ws://localhost" + HostPaths.Link), CancellationToken.None);
    }

    public static async Task SendAsync(WebSocket ws, object message) =>
        await ws.SendAsync(Encoding.UTF8.GetBytes(JsonSerializer.Serialize(message)), WebSocketMessageType.Text, true, CancellationToken.None);

    /// <summary>The next text message the server sends, or null when it closed the link (waits at most five seconds).</summary>
    public static async Task<JsonElement?> ReceiveAsync(WebSocket ws)
    {
        using var cts = new CancellationTokenSource(TimeSpan.FromSeconds(5));
        var buffer = new byte[16 * 1024];
        try
        {
            var r = await ws.ReceiveAsync(buffer, cts.Token);
            return r.MessageType == WebSocketMessageType.Close ? null : JsonDocument.Parse(buffer.AsMemory(0, r.Count)).RootElement.Clone();
        }
        catch (WebSocketException) { return null; }
        catch (IOException) { return null; }
        catch (ObjectDisposedException) { return null; }
    }

    /// <summary>The agent's hello and the answer to it: "welcome" (or "bye" for an agent that is too old).</summary>
    public static async Task<string?> HelloAsync(WebSocket ws, string version = "0.7.1", string platform = "linux", string[]? caps = null, string? role = null)
    {
        var hello = new Dictionary<string, object> { ["t"] = "hello", ["agent"] = version, ["platform"] = platform, ["hostname"] = "test-machine", ["os"] = "Test OS", ["caps"] = caps ?? ["desktop", "host", "sysinfo"], ["allow"] = new[] { "updates" } };
        if (role is not null) hello["role"] = role;          // an agent of 0.14 with --role says it; an older one does not
        await SendAsync(ws, hello);
        return (await ReceiveAsync(ws))?.GetProperty("t").GetString();
    }

    public async ValueTask DisposeAsync()
    {
        await Kit.DisposeAsync();
        Directory.Delete(Files, true);
    }
}
