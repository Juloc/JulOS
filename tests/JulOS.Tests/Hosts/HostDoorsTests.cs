using System.Net;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using JulOS.Hosts;
using JulOS.Hub;
using JulOS.Links;
using JulOS.Tests.Import;
using JulOS.Tests.Tools;
using JulOS.Vault;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Hosts;

/// <summary>The doors that are no pages (step 6a): the lists must equal what the host maps (SEC-03), the agent's files are public and only the named ones, and the door for apps (decision 56) answers to the right <c>hosts</c> for one person and no other.</summary>
public class HostDoorsTests
{
    private static List<(string, string)> Mapped(IServiceProvider services, Func<string, bool> under) =>
        [.. services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } t && under(t))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => (m, e.RoutePattern.RawText!)))
            .OrderBy(d => d.Item2).ThenBy(d => d.Item1)];

    private static List<(string, string)> Listed(IEnumerable<Base.Web.RawDoor> doors) => [.. doors.Select(d => (d.Method, d.Path)).OrderBy(d => d.Path).ThenBy(d => d.Method)];

    [Fact]
    public async Task The_lists_of_the_agent_files_and_app_doors_are_what_the_host_maps()
    {
        await using var h = await HostsHost.StartAsync();
        var services = h.Kit.App.Services;
        Assert.Equal(Listed(HostPaths.AgentDoors), Mapped(services, t => t.StartsWith(HostPaths.AgentPrefix)));
        Assert.Equal(Listed(HostPaths.AppDoors), Mapped(services, t => t.StartsWith(HostPaths.AppPrefix)));
        Assert.Equal(Listed(HostPaths.FileDoors), Mapped(services, t => t.StartsWith("/agent-files")));
        // the public files are in the ONE list of the base's raw doors, the doors under an own door are declared as such (SEC-07)
        Assert.Contains(Listed(Base.Web.RawDoors.Of(JulOSHost.Options)), d => d == ("GET", "/agent-files/{name}"));
        Assert.Contains(JulOSHost.Options.Doors, d => d.Prefix == HostPaths.AgentPrefix);
        Assert.Contains(JulOSHost.Options.Doors, d => d.Prefix == HostPaths.AppPrefix);
        // the paths an installed agent has built in
        Assert.Equal("/api/agent-link", HostPaths.Link);
        Assert.Equal("/api/agent-link/enroll", HostPaths.Enroll);
    }

    [Fact]
    public async Task The_agent_files_are_public_only_the_named_ones_and_the_sums_are_of_the_files_served()
    {
        await using var h = await HostsHost.StartAsync();
        var installer = await h.Kit.Client.GetAsync("/agent-files/install-agent.sh");            // no cookie at all
        Assert.Equal(HttpStatusCode.OK, installer.StatusCode);
        Assert.Contains("made-up installer", await installer.Content.ReadAsStringAsync());
        var sums = (await h.Kit.Client.GetStringAsync("/agent-files/SHA256SUMS")).Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(l => l.Split("  ")).ToDictionary(p => p[1], p => p[0]);
        Assert.Equal(["install-agent.sh", "julos-agent.py"], sums.Keys.Order().ToArray());          // the files that are there
        foreach (var name in sums.Keys) Assert.Equal(sums[name], Convert.ToHexStringLower(System.Security.Cryptography.SHA256.HashData(await h.Kit.Client.GetByteArrayAsync("/agent-files/" + name))));
        foreach (var name in new[] { "julos-agent-helper.py", "secret.key", "..%2Fsecret.key", "install-agent.sh.bak", "nothing" })
            Assert.Equal(HttpStatusCode.NotFound, (await h.Kit.Client.GetAsync("/agent-files/" + name)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await h.Kit.Client.GetAsync("/agent-files/")).StatusCode);
        // the signature beside a served file, and beside nothing else
        foreach (var name in new[] { "julos-agent.py.sig", "secret.key.sig", "julos-agent.py.sig.sig" }) await File.WriteAllTextAsync(Path.Combine(h.Files, name), "made-up signature " + name);
        Assert.Equal("made-up signature julos-agent.py.sig", await h.Kit.Client.GetStringAsync("/agent-files/julos-agent.py.sig"));
        foreach (var name in new[] { "secret.key.sig", "julos-agent.py.sig.sig", "install-agent.sh.sig" })
            Assert.Equal(HttpStatusCode.NotFound, (await h.Kit.Client.GetAsync("/agent-files/" + name)).StatusCode);
    }

    [Fact]
    public async Task The_files_of_the_real_image_are_all_there_and_the_installer_names_the_old_paths()
    {
        var dir = Path.Combine(AppContext.BaseDirectory, "agent-files");
        foreach (var name in AgentRelease.Files) Assert.True(File.Exists(Path.Combine(dir, name)), name);
        var release = new AgentRelease();
        Assert.NotNull(release.Latest());
        Assert.Contains("/agent-files/", await File.ReadAllTextAsync(Path.Combine(dir, "install-agent.sh")));
    }

    // ---- the door for apps ----

    private sealed class Door : IAsyncDisposable
    {
        public ToolsHost Host = null!;
        public string Key = ConnectRules.NewKey(), KeyNoScope = ConnectRules.NewKey(), VaultKey = ConnectRules.NewKey();

        public static async Task<Door> StartAsync()
        {
            var d = new Door { Host = await ToolsHost.StartAsync(connectAi: false) };
            await d.Link("https://a.example.com", d.Key, "hosts", signedIn: true);
            await d.Link("https://b.example.com", d.KeyNoScope, "notify");
            await d.Link("https://c.example.com", d.VaultKey, "vault");
            return d;
        }

        private async Task Link(string origin, string key, string scope, bool signedIn = false)
        {
            var id = Guid.NewGuid();
            await LinkRow(id, origin, key, scope);
            // the app of the door for machines is signed in through the made-up client of the install (the member holds the role "editor" in it, the owner no row but admin in every app): a person must hold a role in the calling app
            if (signedIn) await Host.Data.ExecAsync("insert into app_links (connected_app_id, oidc_app_id, app_id, origin) values ($1, $2, 'todo', $3)", id, OldInstall.AppId, origin);
        }

        private Task LinkRow(Guid id, string origin, string key, string scope) => Host.Data.ExecAsync(
            "insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, $2, 'An app', $3, $4, $5, now(), 'app', $6)", id, origin, origin + "/connect/back", new[] { scope }, ConnectRules.Hash(key), OldInstall.IssuerAddress);

        public async Task<(HttpStatusCode Status, string Raw, JsonElement Body)> GetAsync(string? key, string? sub, string path = HostPaths.AppPrefix, string header = PersonSubs.Header)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            if (key is not null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
            if (sub is not null) request.Headers.TryAddWithoutValidation(header, sub);
            using var response = await Host.Client.SendAsync(request);
            var raw = await response.Content.ReadAsStringAsync();
            return (response.StatusCode, raw, raw.Length > 0 ? JsonDocument.Parse(raw).RootElement.Clone() : default);
        }

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    [Fact]
    public async Task The_door_needs_the_key_of_an_app_with_the_right_hosts_and_names_the_person_in_one_header_for_all_JulOS_doors()
    {
        await using var d = await Door.StartAsync();
        var sub = OldInstall.MemberSub.ToString();
        Assert.Equal("X-JulOS-Person", PersonSubs.Header);
        Assert.Equal(PersonSubs.Header, VaultPaths.PersonHeader);          // the vault uses the same header
        Assert.Equal(HttpStatusCode.Unauthorized, (await d.GetAsync(null, sub)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await d.GetAsync("wrong", sub)).Status);
        Assert.True((await d.GetAsync(d.KeyNoScope, sub)).Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
        Assert.True((await d.GetAsync(d.VaultKey, sub)).Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);          // a key with another right does not open it
        Assert.Equal(HttpStatusCode.OK, (await d.GetAsync(d.Key, sub)).Status);
        // the old header of the vault names nobody any more
        var old = await d.GetAsync(d.Key, sub, header: "X-Vault-Person");
        Assert.Equal(HttpStatusCode.NotFound, old.Status);
        Assert.Equal("unknown_person", old.Body.GetProperty("error").GetProperty("code").GetString());
        var oldVault = await d.GetAsync(d.VaultKey, sub, VaultPaths.Entries, "X-Vault-Person");
        Assert.Equal("unknown_person", oldVault.Body.GetProperty("error").GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.OK, (await d.GetAsync(d.VaultKey, sub, VaultPaths.Entries)).Status);
    }

    [Fact]
    public async Task The_door_lists_the_machines_of_that_person_only_in_the_shape_of_the_docs_and_an_unknown_or_blocked_person_is_one_answer()
    {
        await using var d = await Door.StartAsync();
        var data = d.Host.Data;
        var member = Guid.NewGuid();
        await data.ExecAsync("insert into hosts (id, user_id, name, hostname, os, created_at) values ($1, $2, 'Test Server', 'test-server', 'Test OS 2', '2026-01-02T10:00:00Z')", member, OldInstall.MemberId);
        await data.ExecAsync("insert into hosts (id, user_id, name, created_at) values ($1, $2, 'Test Bare', '2026-01-03T10:00:00Z')", Guid.NewGuid(), OldInstall.MemberId);
        await data.ExecAsync("insert into hosts (id, user_id, name) values ($1, $2, 'Owner Desktop')", Guid.NewGuid(), OldInstall.OwnerId);
        await data.ExecAsync("insert into agents (host_id, user_id, token_hash, last_seen, version, platform, caps) values ($1, $2, 'made-up-hash', '2026-01-09T10:00:00Z', '0.5.0', 'linux-host', array['host', 'sysinfo'])", member, OldInstall.MemberId);

        var answer = await d.GetAsync(d.Key, OldInstall.MemberSub.ToString());
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        var hosts = answer.Body.GetProperty("hosts").EnumerateArray().ToList();
        Assert.Equal(["Test Server", "Test Bare"], hosts.Select(x => x.GetProperty("name").GetString()).ToArray());          // this person's, oldest first; Owner Desktop is not here
        var first = hosts[0];
        Assert.Equal(member, first.GetProperty("id").GetGuid());
        Assert.Equal("test-server", first.GetProperty("hostname").GetString());
        Assert.Equal("Test OS 2", first.GetProperty("os").GetString());
        var agent = first.GetProperty("agent");
        Assert.False(agent.GetProperty("online").GetBoolean());
        Assert.Equal("0.5.0", agent.GetProperty("version").GetString());
        Assert.Equal("linux-host", agent.GetProperty("platform").GetString());
        Assert.Equal("host", agent.GetProperty("kind").GetString());
        Assert.Equal(["host", "sysinfo"], agent.GetProperty("caps").EnumerateArray().Select(x => x.GetString()).ToArray());
        Assert.Equal(DateTimeOffset.Parse("2026-01-09T10:00:00Z"), agent.GetProperty("lastSeen").GetDateTimeOffset());
        Assert.Equal(JsonValueKind.Null, hosts[1].GetProperty("agent").ValueKind);
        Assert.Equal(["agent", "hostname", "id", "name", "os"], first.EnumerateObject().Select(p => p.Name).Order().ToArray());
        Assert.Equal(["caps", "kind", "lastSeen", "online", "platform", "version"], agent.EnumerateObject().Select(p => p.Name).Order().ToArray());
        Assert.DoesNotContain("made-up-hash", answer.Raw);          // never the token's hash

        // the owner of the centre holds admin in every app without a row of oidc_roles (the centre gives the owner none): served with the owner's own machines
        var owner = await d.GetAsync(d.Key, OldInstall.OwnerSub.ToString());
        Assert.Equal(HttpStatusCode.OK, owner.Status);
        Assert.Equal(["Owner Desktop"], owner.Body.GetProperty("hosts").EnumerateArray().Select(x => x.GetProperty("name").GetString()).ToArray());

        foreach (var sub in new[] { Guid.NewGuid().ToString(), "not-a-sub", "" })
        {
            var no = await d.GetAsync(d.Key, sub);
            Assert.Equal(HttpStatusCode.NotFound, no.Status);
            Assert.Equal("unknown_person", no.Body.GetProperty("error").GetProperty("code").GetString());
        }
        Assert.Equal("unknown_person", (await d.GetAsync(d.Key, null)).Body.GetProperty("error").GetProperty("code").GetString());
        await data.ExecAsync("update users set state = 'blocked' where id = $1", OldInstall.MemberId);
        var blocked = await d.GetAsync(d.Key, OldInstall.MemberSub.ToString());
        Assert.Equal(HttpStatusCode.NotFound, blocked.Status);
        Assert.Equal("unknown_person", blocked.Body.GetProperty("error").GetProperty("code").GetString());
    }

    [Fact]
    public async Task The_door_serves_a_person_who_holds_a_role_in_the_calling_app_and_the_owner_of_the_centre_and_answers_everybody_else_as_not_found()
    {
        await using var d = await Door.StartAsync();
        var data = d.Host.Data;
        await data.ExecAsync("insert into hosts (id, user_id, name) values ($1, $2, 'Guest Desktop')", Guid.NewGuid(), OldInstall.GuestId);
        var guestSub = OldInstall.GuestSub.ToString();
        // the guest exists and has a machine, but holds a role only in ANOTHER app: the same answer as for a sub nobody has
        var none = await d.GetAsync(d.Key, guestSub);
        var nobody = await d.GetAsync(d.Key, Guid.NewGuid().ToString());
        Assert.Equal((HttpStatusCode.NotFound, "unknown_person"), (none.Status, none.Body.GetProperty("error").GetProperty("code").GetString()));
        Assert.Equal(nobody.Raw, none.Raw);
        Assert.DoesNotContain("Guest Desktop", none.Raw);
        // a role the app does not offer any more counts for nothing
        await data.ExecAsync("insert into oidc_roles (app_id, user_id, role) values ($1, $2, 'gone')", OldInstall.AppId, OldInstall.GuestId);
        Assert.Equal(HttpStatusCode.NotFound, (await d.GetAsync(d.Key, guestSub)).Status);
        // a role the app offers: served
        await data.ExecAsync("update oidc_roles set role = 'user' where app_id = $1 and user_id = $2", OldInstall.AppId, OldInstall.GuestId);
        Assert.Equal(HttpStatusCode.OK, (await d.GetAsync(d.Key, guestSub)).Status);
        // the owner of the centre has no row and is served all the same (admin in every app), and so is the member with a role
        Assert.Equal(0L, await data.ScalarAsync<long>("select count(*) from oidc_roles where user_id = $1", OldInstall.OwnerId));
        Assert.Equal(HttpStatusCode.OK, (await d.GetAsync(d.Key, OldInstall.OwnerSub.ToString())).Status);
        Assert.Equal(HttpStatusCode.OK, (await d.GetAsync(d.Key, OldInstall.MemberSub.ToString())).Status);
        // a switched-off client serves nobody, not the owner either
        await data.ExecAsync("update oidc_apps set enabled = false where id = $1", OldInstall.AppId);
        Assert.Equal(HttpStatusCode.NotFound, (await d.GetAsync(d.Key, OldInstall.OwnerSub.ToString())).Status);
        await data.ExecAsync("update oidc_apps set enabled = true where id = $1", OldInstall.AppId);
        // an app whose link has no sign-in client has no people at all, not the owner either
        await data.ExecAsync("update app_links set oidc_app_id = null");
        Assert.Equal(HttpStatusCode.NotFound, (await d.GetAsync(d.Key, OldInstall.MemberSub.ToString())).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await d.GetAsync(d.Key, OldInstall.OwnerSub.ToString())).Status);
    }

    [Fact]
    public async Task The_scope_hosts_is_offered_with_its_text_in_both_languages()
    {
        Assert.Contains(LinkRules.Scopes, s => s.Key == "hosts" && s.TextKey == "connect.scope.hosts");
        Assert.Contains("hosts", LinkRules.Offered);
        Assert.Equal(["hosts"], LinkRules.Cap(["hosts", "nothing"]));
        await Task.CompletedTask;
    }
}
