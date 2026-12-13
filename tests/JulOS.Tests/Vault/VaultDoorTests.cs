using System.Net;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using JulOS.Links;
using JulOS.Tests.Import;
using JulOS.Tests.Tools;
using JulOS.Vault;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Vault;

/// <summary>The vault door (docs/VAULT.md): the key of a connected app with the right <c>vault</c> is the namespace, the person is named by the sub, the value is kept as sent and sealed.</summary>
public class VaultDoorTests
{
    private sealed class Vault : IAsyncDisposable
    {
        public ToolsHost Host = null!;
        public string KeyA = ConnectRules.NewKey(), KeyB = ConnectRules.NewKey(), KeyNoScope = ConnectRules.NewKey();
        public Guid AppA = Guid.NewGuid();
        public HttpClient Client => Host.Client;

        public static async Task<Vault> StartAsync()
        {
            var v = new Vault { Host = await ToolsHost.StartAsync(connectAi: false) };
            await v.Link(v.AppA, "https://a.example.com", v.KeyA, "vault");
            await v.Link(Guid.NewGuid(), "https://b.example.com", v.KeyB, "vault");
            await v.Link(Guid.NewGuid(), "https://c.example.com", v.KeyNoScope, "notify");
            return v;
        }

        private Task Link(Guid id, string origin, string key, string scope) => Host.Data.ExecAsync(
            "insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, $2, 'An app', $3, $4, $5, now(), 'app', $6)", id, origin, origin + "/connect/back", new[] { scope }, ConnectRules.Hash(key), OldInstall.IssuerAddress);

        public sealed record Answer(HttpStatusCode Status, string Raw, JsonElement Body)
        {
            public string? Code => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty("error", out var e) ? e.GetProperty("code").GetString() : null;
            public int Version => Body.GetProperty("version").GetInt32();
        }

        public async Task<Answer> SendAsync(HttpMethod method, string path, string? body = null, string? key = null, string? ifMatch = null, string? sub = null, bool noKey = false)
        {
            using var request = new HttpRequestMessage(method, path);
            if (!noKey) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + (key ?? KeyA));
            request.Headers.TryAddWithoutValidation(VaultPaths.PersonHeader, sub ?? OldInstall.MemberSub.ToString());
            if (ifMatch is not null) request.Headers.TryAddWithoutValidation("If-Match", ifMatch);
            if (body is not null) request.Content = new StringContent(body, Encoding.UTF8, "application/json");
            using var response = await Client.SendAsync(request);
            var raw = await response.Content.ReadAsStringAsync();
            JsonElement json = default;
            if (raw.Length > 0) { try { json = JsonDocument.Parse(raw).RootElement.Clone(); } catch (JsonException) { } }
            return new Answer(response.StatusCode, raw, json);
        }

        public Task<Answer> PutAsync(string key, string body, string ifMatch = "0", string? appKey = null, string? sub = null) => SendAsync(HttpMethod.Put, VaultPaths.Entries + "/" + key, body, appKey, ifMatch, sub);
        public Task<Answer> GetAsync(string key, string? appKey = null, string? sub = null) => SendAsync(HttpMethod.Get, VaultPaths.Entries + "/" + key, null, appKey, null, sub);

        public ValueTask DisposeAsync() => Host.DisposeAsync();
    }

    [Fact]
    public async Task The_list_of_the_vault_doors_is_what_the_host_maps_under_the_prefix()
    {
        await using var v = await Vault.StartAsync();
        var mapped = v.Host.Centre.Kit.App.Services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>()
            .Where(e => e.RoutePattern.RawText is { } t && t.StartsWith(VaultPaths.Prefix))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => (m, e.RoutePattern.RawText!))).OrderBy(d => d.Item2).ThenBy(d => d.m).ToList();
        Assert.Equal(VaultPaths.RawDoors.Select(d => (d.Method, d.Path)).OrderBy(d => d.Path).ThenBy(d => d.Method).ToList(), mapped);
    }

    [Fact]
    public async Task A_missing_or_wrong_key_is_401_and_a_key_without_the_right_is_refused()
    {
        await using var v = await Vault.StartAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await v.SendAsync(HttpMethod.Get, VaultPaths.Entries, noKey: true)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await v.SendAsync(HttpMethod.Get, VaultPaths.Entries, key: "wrong")).Status);
        var no = await v.SendAsync(HttpMethod.Get, VaultPaths.Entries, key: v.KeyNoScope);
        Assert.True(no.Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.Unauthorized, (await v.PutAsync("x", "1", appKey: v.KeyNoScope)).Status);
    }

    [Fact]
    public async Task Create_read_list_replace_and_delete_go_round_with_versions_and_the_value_stays_as_sent()
    {
        await using var v = await Vault.StartAsync();
        const string Raw = "{ \"host\" :  \"192.0.2.10\",\n \"n\": 1.50 }";
        var made = await v.PutAsync("conn.one", Raw);
        Assert.Equal(HttpStatusCode.OK, made.Status);
        Assert.Equal(1, made.Version);
        await v.PutAsync("a-first", "\"text\"");

        var list = await v.SendAsync(HttpMethod.Get, VaultPaths.Entries);
        var entries = list.Body.GetProperty("entries").EnumerateArray().ToList();
        Assert.Equal(["a-first", "conn.one"], entries.Select(e => e.GetProperty("key").GetString()));
        Assert.Equal(Encoding.UTF8.GetByteCount(Raw), entries[1].GetProperty("size").GetInt32());

        var read = await v.GetAsync("conn.one");
        Assert.Equal(1, read.Body.GetProperty("version").GetInt32());
        Assert.Contains("\"value\":" + Raw + "}", read.Raw);          // byte for byte, not reformatted

        var replaced = await v.PutAsync("conn.one", "[1,2]", "1");
        Assert.Equal(2, replaced.Version);
        Assert.Equal(2, (await v.GetAsync("conn.one")).Body.GetProperty("version").GetInt32());

        Assert.Equal(HttpStatusCode.NoContent, (await v.SendAsync(HttpMethod.Delete, VaultPaths.Entries + "/conn.one", ifMatch: "2")).Status);
        var gone = await v.GetAsync("conn.one");
        Assert.Equal(HttpStatusCode.NotFound, gone.Status);
        Assert.Equal("not_found", gone.Code);
        Assert.Equal("not_found", (await v.SendAsync(HttpMethod.Delete, VaultPaths.Entries + "/conn.one", ifMatch: "1")).Code);
    }

    [Fact]
    public async Task A_stale_version_is_409_with_the_current_one_and_a_missing_if_match_is_428()
    {
        await using var v = await Vault.StartAsync();
        await v.PutAsync("k", "1");
        await v.PutAsync("k", "2", "1");
        var create = await v.PutAsync("k", "3", "0");                 // create over an existing entry
        Assert.Equal(HttpStatusCode.Conflict, create.Status);
        Assert.Equal("conflict", create.Code);
        Assert.Equal(2, create.Version);
        var stale = await v.PutAsync("k", "3", "1");
        Assert.Equal((HttpStatusCode.Conflict, 2), (stale.Status, stale.Version));
        var del = await v.SendAsync(HttpMethod.Delete, VaultPaths.Entries + "/k", ifMatch: "1");
        Assert.Equal((HttpStatusCode.Conflict, 2), (del.Status, del.Version));
        Assert.Equal(HttpStatusCode.Conflict, (await v.PutAsync("other", "1", "5")).Status);          // replace of an entry that is not there
        Assert.Equal((HttpStatusCode)428, (await v.SendAsync(HttpMethod.Put, VaultPaths.Entries + "/k", "1")).Status);
        Assert.Equal("version_needed", (await v.SendAsync(HttpMethod.Put, VaultPaths.Entries + "/k", "1")).Code);
        Assert.Equal((HttpStatusCode)428, (await v.SendAsync(HttpMethod.Delete, VaultPaths.Entries + "/k")).Status);
        Assert.Contains("\"value\":2", (await v.GetAsync("k")).Raw);          // nothing changed
    }

    [Fact]
    public async Task One_app_never_sees_the_entries_of_another_and_an_unknown_or_blocked_person_is_404()
    {
        await using var v = await Vault.StartAsync();
        await v.PutAsync("shared-name", "{\"secret\":\"A-only\"}");
        Assert.Equal(HttpStatusCode.NotFound, (await v.GetAsync("shared-name", v.KeyB)).Status);
        Assert.Empty((await v.SendAsync(HttpMethod.Get, VaultPaths.Entries, key: v.KeyB)).Body.GetProperty("entries").EnumerateArray());
        Assert.Equal(HttpStatusCode.NotFound, (await v.SendAsync(HttpMethod.Delete, VaultPaths.Entries + "/shared-name", key: v.KeyB, ifMatch: "1")).Status);
        Assert.Equal(1, (await v.PutAsync("shared-name", "\"B\"", appKey: v.KeyB)).Version);          // B has its own entry of that name
        Assert.Contains("A-only", (await v.GetAsync("shared-name")).Raw);

        var unknown = await v.GetAsync("shared-name", sub: Guid.NewGuid().ToString());
        Assert.Equal((HttpStatusCode.NotFound, "unknown_person"), (unknown.Status, unknown.Code));
        Assert.Equal("unknown_person", (await v.GetAsync("shared-name", sub: "not-a-guid")).Code);
        Assert.Equal("unknown_person", (await v.PutAsync("x", "1", sub: Guid.NewGuid().ToString())).Code);
        await v.Host.Data.ExecAsync("update users set state = 'blocked' where id = $1", OldInstall.MemberId);
        Assert.Equal("unknown_person", (await v.GetAsync("shared-name")).Code);
    }

    [Fact]
    public async Task Bad_keys_bad_json_and_too_large_values_are_refused_and_so_is_a_full_vault()
    {
        await using var v = await Vault.StartAsync();
        foreach (var key in new[] { "Upper", "-lead", ".dot", new string('a', 101), "a%20b" })
            Assert.Equal("bad_key", (await v.PutAsync(key, "1")).Code);
        Assert.Equal("bad_key", (await v.GetAsync("Upper")).Code);
        Assert.Equal(HttpStatusCode.OK, (await v.PutAsync(new string('a', 100), "1")).Status);

        Assert.Equal((HttpStatusCode.BadRequest, "bad_json"), ((await v.PutAsync("j", "{nope")).Status, (await v.PutAsync("j", "{nope")).Code));
        Assert.Equal("bad_json", (await v.PutAsync("j", "")).Code);
        Assert.Equal("bad_json", (await v.PutAsync("j", "1 2")).Code);
        Assert.Equal("bad_version", (await v.PutAsync("j", "1", "abc")).Code);

        var big = "\"" + new string('x', VaultRules.MaxValueBytes) + "\"";
        var tooLarge = await v.PutAsync("big", big);
        Assert.Equal((HttpStatusCode.RequestEntityTooLarge, "too_large"), (tooLarge.Status, tooLarge.Code));
        Assert.Equal(HttpStatusCode.OK, (await v.PutAsync("fits", "\"" + new string('x', VaultRules.MaxValueBytes - 2) + "\"")).Status);

        // the total: 64 KiB entries up to 4 MiB, then "full"; replacing a big one with a small one still works
        for (var i = 0; i < 62; i++) Assert.Equal(HttpStatusCode.OK, (await v.PutAsync("t" + i, "\"" + new string('y', VaultRules.MaxValueBytes - 2) + "\"")).Status);          // "fits" holds one more
        var full = await v.PutAsync("one-more", "\"" + new string('y', VaultRules.MaxValueBytes - 2) + "\"");
        Assert.Equal((HttpStatusCode.Conflict, "full"), (full.Status, full.Code));
        Assert.Equal(HttpStatusCode.OK, (await v.PutAsync("t0", "1", "1")).Status);
        Assert.Equal(HttpStatusCode.OK, (await v.PutAsync("one-more", "1")).Status);
    }

    [Fact]
    public async Task At_most_500_entries()
    {
        await using var v = await Vault.StartAsync();
        var appId = v.AppA;
        var user = OldInstall.MemberId;
        await v.Host.Data.ExecAsync("insert into vault_entries (id, app_id, user_id, key, version, value, size, updated_at) select gen_random_uuid(), $1, $2, 'e' || g, 1, '\\x00'::bytea, 1, now() from generate_series(1, 500) g", appId, user);
        Assert.Equal("full", (await v.PutAsync("e-new", "1")).Code);
        Assert.Equal(HttpStatusCode.OK, (await v.PutAsync("e1", "1", "1")).Status);          // a replace is not one more
    }

    [Fact]
    public async Task The_stored_bytes_are_not_the_plaintext_and_the_entries_go_with_the_person()
    {
        await using var v = await Vault.StartAsync();
        await v.PutAsync("c", "{\"password\":\"MARKER-9f3b\"}");
        Assert.Equal(1, await v.Host.Data.ScalarAsync<long>("select count(*) from vault_entries"));
        Assert.Equal(0, await v.Host.Data.ScalarAsync<long>("select count(*) from vault_entries where position('MARKER-9f3b'::bytea in value) > 0 or encode(value, 'escape') like '%MARKER%'"));
        // a value copied to another row does not open: it is bound to its row's id
        await v.Host.Data.ExecAsync("update vault_entries set id = gen_random_uuid()");
        Assert.Equal(HttpStatusCode.InternalServerError, (await v.GetAsync("c")).Status);
        await v.Host.Data.ExecAsync("delete from vault_entries");
        await v.PutAsync("c", "1");
        await v.Host.Data.ExecAsync("delete from users where id = $1", OldInstall.MemberId);
        Assert.Equal(0, await v.Host.Data.ScalarAsync<long>("select count(*) from vault_entries"));
    }
}
