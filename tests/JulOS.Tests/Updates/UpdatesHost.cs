using System.Net;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using JulOS.Hosts;
using JulOS.Hub;
using JulOS.Tests.Import;
using JulOS.Tests.Store;
using JulOS.Updates;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Updates;

/// <summary>
/// The new JulOS with the store (the docker app is a stand-in) and the machines of two made-up people: the member (a role in the calling app) has a server whose agent is behind the shipped file, the owner of the centre has a desktop whose agent is behind too, and the guest has a machine
/// but no role in the app. An app of the scope <c>updates</c> is linked with its sign-in client; one more holds another scope. Nobody here is real (SEC-06).
/// </summary>
internal sealed class UpdatesHost : IAsyncDisposable
{
    public const string ShippedVersion = "0.9.0";
    public readonly string Key = ConnectRules.NewKey(), KeyOther = ConnectRules.NewKey();
    public StoreHost Store { get; private set; } = null!;
    public Guid MemberHost { get; } = Guid.NewGuid();
    public Guid OwnerHost { get; } = Guid.NewGuid();
    public Guid GuestHost { get; } = Guid.NewGuid();
    private string _files = "";

    public FakeDockerApp Docker => Store.Docker;
    public Npgsql.NpgsqlDataSource Data => Store.Links.Centre.Data;
    public HttpClient Client => Store.Links.Centre.Client;
    public ManualTime Clock => Store.Links.Centre.Clock;
    public IServiceProvider Services => Store.Links.Centre.Kit.App.Services;
    public UpdateWorker Worker => Services.GetRequiredService<UpdateWorker>();

    public static async Task<UpdatesHost> StartAsync(string agentVersionShipped = ShippedVersion)
    {
        var h = new UpdatesHost { _files = Path.Combine(Path.GetTempPath(), "julos-update-files-" + Guid.NewGuid().ToString("N")) };
        Directory.CreateDirectory(h._files);
        await File.WriteAllTextAsync(Path.Combine(h._files, "julos-agent.py"), $"# a made-up agent\nAGENT_VERSION = \"{agentVersionShipped}\"\n");
        h.Store = await StoreHost.StartAsync(more: s => s.AddSingleton(new AgentRelease(h._files)));
        var d = h.Data;
        await d.ExecAsync("insert into hosts (id, user_id, name) values ($1, $2, 'Member Server'), ($3, $4, 'Owner Desktop'), ($5, $6, 'Guest Laptop')", CancellationToken.None, h.MemberHost, OldInstall.MemberId, h.OwnerHost, OldInstall.OwnerId, h.GuestHost, OldInstall.GuestId);
        await h.AddAgentAsync(h.MemberHost, OldInstall.MemberId, "0.7.1");
        await h.AddAgentAsync(h.OwnerHost, OldInstall.OwnerId, "0.7.1");
        await h.AddAgentAsync(h.GuestHost, OldInstall.GuestId, "0.7.1");
        await h.LinkAsync(Guid.NewGuid(), "https://rechner.example.com", h.Key, "updates", signedIn: true);
        await h.LinkAsync(Guid.NewGuid(), "https://other.example.com", h.KeyOther, "hosts", signedIn: true);
        return h;
    }

    public Task AddAgentAsync(Guid host, Guid user, string version) =>
        Data.ExecAsync("insert into agents (host_id, user_id, token_hash, created_at, last_seen, version, platform, role) values ($1, $2, $3, now(), now(), $4, 'linux', 'host')", CancellationToken.None, host, user, AgentCredentials.HashToken(AgentCredentials.NewToken()), version);

    private async Task LinkAsync(Guid id, string origin, string key, string scope, bool signedIn)
    {
        await Data.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, $2, 'An app', $3, $4, $5, now(), 'app', $6)", CancellationToken.None,
            id, origin, origin + "/connect/back", new[] { scope }, ConnectRules.Hash(key), OldInstall.IssuerAddress);
        if (signedIn) await Data.ExecAsync("insert into app_links (connected_app_id, oidc_app_id, app_id, origin) values ($1, $2, 'rechner', $3)", CancellationToken.None, id, OldInstall.AppId, origin);
    }

    /// <summary>The docker app's catalog as the stand-in sends it: the store apps installed and the version that runs.</summary>
    public void Install(string app, string running)
    {
        Docker.Installed.Add(app);
        Docker.Extras[app] = new() { ["runningVersion"] = running, ["renewKeeps"] = true };
    }

    public async Task RefreshAsync() => await Worker.RefreshAsync(CancellationToken.None);

    public sealed record Answer(HttpStatusCode Status, string Raw, JsonElement Body)
    {
        public string? Code => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty("error", out var e) ? e.GetProperty("code").GetString() : null;
    }

    public async Task<Answer> SendAsync(HttpMethod method, string path, string? key, string? sub, string? body = null)
    {
        using var request = new HttpRequestMessage(method, path);
        if (key is not null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
        if (sub is not null) request.Headers.TryAddWithoutValidation(PersonSubs.Header, sub);
        if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
        using var response = await Client.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        JsonElement parsed = default;
        if (raw.Length > 0) { try { parsed = JsonDocument.Parse(raw).RootElement.Clone(); } catch (JsonException) { /* a plain-text refusal of the guard */ } }
        return new Answer(response.StatusCode, raw, parsed);
    }

    public Task<Answer> ListAsync(string? sub, string? key = null) => SendAsync(HttpMethod.Get, UpdatePaths.Prefix, key ?? Key, sub);
    public Task<Answer> StartUpdateAsync(string? sub, string id, string? key = null) => SendAsync(HttpMethod.Post, UpdatePaths.Start, key ?? Key, sub, JsonSerializer.Serialize(new { id }));
    public Task<Answer> JobAsync(string? sub, string jobId, string? key = null) => SendAsync(HttpMethod.Get, UpdatePaths.Prefix + "/jobs/" + jobId, key ?? Key, sub);

    public async Task<long> CountNoticesAsync(Guid user, string kind) =>
        (await Data.ScalarAsync<long>("select count(*) from notifications where user_id = $1 and kind = $2", CancellationToken.None, user, kind))!;

    public async ValueTask DisposeAsync()
    {
        await Store.DisposeAsync();
        try { Directory.Delete(_files, true); } catch (IOException) { }
    }
}

/// <summary>A connected agent of a role and version in the running app's <see cref="AgentLinks"/> (the fake socket of the agent link tests), until it is disposed.</summary>
internal sealed class FakeAgent(JulOS.Tests.Hosts.AgentLinkTests.FakeSocket socket, Task run) : IAsyncDisposable
{
    public static async Task<FakeAgent> ConnectAsync(AgentLinks links, Guid host, Guid user, string role, string version, bool takesUpdates = false, bool breaks = false)
    {
        var socket = new JulOS.Tests.Hosts.AgentLinkTests.FakeSocket(version, takesUpdates, breaks);
        var run = links.RunAsync(socket, host, user, role, false, "0.9.0", _ => Task.CompletedTask, CancellationToken.None);
        for (var i = 0; i < 100 && links.Status(host, role) is null; i++) await Task.Delay(50);
        return new FakeAgent(socket, run);
    }

    public async ValueTask DisposeAsync()
    {
        socket.Abort();
        await run;
    }
}
