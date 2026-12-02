using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using Microsoft.AspNetCore.Http;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.Tokens;
using static JulOS.Backend.Tests.ApiKit;

namespace JulOS.Backend.Tests;

/// <summary>
/// The key doors for hub statements and approvals (docs/TOOL-STATEMENTS.md): <c>/api/tools/v1/statement</c> and <c>/proposals...</c>, and the person's side <c>/api/mcp/approvals</c>. Real middleware and database. The security tests are the
/// ones named for what they refuse: a key that is not the AI app's, a missing scope, an unknown person, a person who is not the client's, level none, an agent that is never freed, the stored audience, and the values that never reach a push or a history.
/// </summary>
public sealed class ToolStatementDoorTests
{
    private const string NotesOrigin = "https://Notes.Example.com:8443";            // stored byte for byte: mixed case and a port that is not the default
    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private sealed record Reply(HttpStatusCode Status, JsonElement Body, string Raw)
    {
        public string? Code => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty("error", out var e) ? (e.ValueKind == JsonValueKind.Object ? e.GetProperty("code").GetString() : e.GetString()) : null;
        public string? Str(string name) => Body.TryGetProperty(name, out var v) ? v.GetString() : null;
    }

    private sealed class Rig : IAsyncDisposable
    {
        public required OidcRig Oidc; public required ManualTime Time; public required Guid AiAppId; public required string Key; public required OidcRig.App Notes; public required AppLink NotesLink;
        public Guid OwnerSub, UserB, SubB; public string CookieB = "";
        public HttpClient Http => Oidc.Http;
        public IServiceProvider Sp => Oidc.Server.Services;
        public TestDb Db => Oidc.Db;
        public ValueTask DisposeAsync() => Oidc.DisposeAsync();

        /// <summary>The server with the switch on, the AI app linked, an app "Notes" (the owner is its admin) and a second person B (member of Notes, own session, no second-factor grant).</summary>
        public static async Task<Rig> CreateAsync()
        {
            var time = new ManualTime(DateTimeOffset.UtcNow);
            var oidc = await OidcRig.CreateAsync(time: time);
            var sp = oidc.Server.Services;
            await sp.GetRequiredService<McpSettings>().SetEnabledAsync(true, Ct);
            var (aiId, key) = await AiLinkKit.SharedAiAppAsync(sp, oidc.OwnerId, Ct);
            var notes = await oidc.AddAppAsync("Notes");
            var link = await sp.GetRequiredService<AppLinkStore>().SaveAsync(NotesOrigin, "Notes", null, notes.Id, NotesOrigin + "/cb", null, Ct);
            var rig = new Rig { Oidc = oidc, Time = time, AiAppId = aiId, Key = key, Notes = notes, NotesLink = link };
            rig.OwnerSub = await oidc.Db.ScalarAsync<Guid>("select oidc_sub from users where id = $1", oidc.OwnerId);
            (rig.CookieB, rig.UserB) = await oidc.SecondPersonAsync("anna");
            rig.SubB = await oidc.Db.ScalarAsync<Guid>("select oidc_sub from users where id = $1", rig.UserB);
            await oidc.AssignAsync(notes, rig.UserB, "member");
            return rig;
        }

        // ---- the key door (the AI app) ----

        public async Task<Reply> Door(HttpMethod method, string path, object? body = null, string? key = null, string? client = "c1", string? name = "Claude Code", bool noKey = false)
        {
            var req = new HttpRequestMessage(method, path);
            if (body is not null) req.Content = JsonContent.Create(body);
            if (!noKey) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key ?? Key);
            if (client is not null) req.Headers.Add("X-Tool-Client", client);
            if (name is not null) req.Headers.Add("X-Tool-Client-Name", name);
            var res = await Http.SendAsync(req, Ct);
            var raw = await res.Content.ReadAsStringAsync(Ct);
            return new Reply(res.StatusCode, raw.Length > 0 && raw[0] == '{' ? JsonDocument.Parse(raw).RootElement.Clone() : default, raw);
        }

        public Task<Reply> Statement(Guid? sub, string tool, object? args = null, string kind = "agent", bool? outside = null, Guid? proposal = null, string client = "c1", string app = NotesOrigin) =>
            Door(HttpMethod.Post, "/api/tools/v1/statement", new { sub, app, kind, tool, arguments = args ?? new { }, outside, proposal }, client: client);

        public Task<Reply> Propose(Guid? sub, string tool, object args, string danger = "routine", string kind = "agent", string client = "c1", string title = "Save an item", string? preview = "It will add one item.", string? reason = "the user asked") =>
            Door(HttpMethod.Post, "/api/tools/v1/proposals", new { sub, app = NotesOrigin, kind, tool, title, danger, arguments = args, preview, reason }, client: client);

        public async Task<McpClient> ClientAsync(string via = "c1") => (await Sp.GetRequiredService<McpClientStore>().FindViaAsync(AiAppId, via, Ct))!;

        /// <summary>Makes the client exist (the first call does) and sets its level for Notes.</summary>
        public async Task<McpClient> LevelAsync(Guid? sub, string level, string kind = "agent", string via = "c1")
        {
            await Statement(sub, "tools/list", kind: kind, client: via);
            var c = await ClientAsync(via);
            Assert.True(await Sp.GetRequiredService<McpClientStore>().SetAppLevelAsync(c.Id, NotesLink.Id, level, Ct));
            return await ClientAsync(via);
        }

        // ---- the person's side ----

        public Task<HttpResponseMessage> Session(HttpMethod method, string url, string cookie, object? body = null) => Http.SendAsync(Req(method, url, cookie, body), Ct);

        public async Task GrantFactorAsync(string cookie)
        {
            var id = await Db.ScalarAsync<Guid>("select id from sessions where hash = $1", SessionTokens.Hash(cookie["julos_sid=".Length..]));
            await Sp.GetRequiredService<SessionStore>().GrantStepUpAsync(id, Time.GetUtcNow().AddMinutes(5), false, Ct);
        }

        public async Task<Guid> OpenRequestAsync(Guid sub, string tool, object args, string danger = "routine", string kind = "agent", string client = "c1")
        {
            var r = await Propose(sub, tool, args, danger, kind, client);
            Assert.True(r.Status is HttpStatusCode.Created or HttpStatusCode.OK, r.Raw);
            return Guid.Parse(r.Str("proposal")!);
        }

        public async Task<HttpResponseMessage> Approve(string cookie, Guid id, object args) => await Session(HttpMethod.Post, $"/api/mcp/approvals/{id}/approve", cookie, new { fingerprint = ToolArgs.Fingerprint(JsonSerializer.Serialize(args)) });
    }

    private static JsonElement Payload(string jwt) => JsonDocument.Parse(System.Text.Encoding.UTF8.GetString(Base64UrlEncoder.DecodeBytes(jwt.Split('.')[1]))).RootElement.Clone();

    // ================================================================ who may ask

    [Fact]
    public async Task The_key_of_an_app_that_is_not_the_AI_app_is_refused_at_every_key_door_and_at_the_old_door_too()
    {
        await using var r = await Rig.CreateAsync();
        var apps = r.Sp.GetRequiredService<AiAppStore>();
        // a key with both scopes whose app link is another app's, one with no link at all, and the AI app's key after its link was revoked
        var (other, otherKey) = await apps.CreateAsync("Calendar", ["tools", "statements"], Ct);
        await r.Sp.GetRequiredService<AppLinkStore>().SaveAsync("https://calendar.example.com", "Calendar", other!.Id, null, "https://calendar.example.com/cb", null, Ct);
        var (_, loose) = await apps.CreateAsync("Loose", ["tools", "statements"], Ct);
        var id = Guid.NewGuid();
        var routes = new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Post, "/api/tools/v1/statement", new { }), (HttpMethod.Post, "/api/tools/v1/proposals", new { }), (HttpMethod.Get, $"/api/tools/v1/proposals/{id}", null),
            (HttpMethod.Post, $"/api/tools/v1/proposals/{id}/end", new { code = "ok" }), (HttpMethod.Post, $"/api/tools/v1/proposals/{id}/gone", null), (HttpMethod.Post, $"/api/tools/v1/proposals/{id}/values", null),
        };
        foreach (var key in new[] { otherKey!, loose! })
        {
            foreach (var (m, path, body) in routes)
            {
                var res = await r.Door(m, path, body, key: key);
                Assert.Equal(HttpStatusCode.Forbidden, res.Status);
                Assert.Equal("not_ai_app", res.Code);
            }
            // the old door (tools/list) had the same hole: any app key with the scope tools. It answers a JSON-RPC error, status 403 for this refusal like scope_missing.
            var old = await r.Door(HttpMethod.Post, "/api/tools/v1", new { jsonrpc = "2.0", id = 1, method = "tools/list" }, key: key);
            Assert.Equal(HttpStatusCode.Forbidden, old.Status);
            Assert.Equal("not_ai_app", old.Body.GetProperty("error").GetProperty("data").GetProperty("code").GetString());
        }
        // the real AI app's key still works at the old door and the new one
        Assert.Equal(HttpStatusCode.OK, (await r.Door(HttpMethod.Post, "/api/tools/v1", new { jsonrpc = "2.0", id = 1, method = "tools/list" })).Status);
        // its link revoked: refused too
        await r.Sp.GetRequiredService<AppLinkStore>().MarkRevokedAsync((await r.Sp.GetRequiredService<AppLinkStore>().FindByAiAppAsync(r.AiAppId, Ct))!.Id, Ct);
        Assert.Equal("not_ai_app", (await r.Statement(r.SubB, "tools/list")).Code);
    }

    [Fact]
    public async Task A_missing_scope_no_key_a_wrong_key_a_blocked_key_and_the_switch_off_are_refused_and_wrong_keys_are_counted()
    {
        await using var r = await Rig.CreateAsync();
        var apps = r.Sp.GetRequiredService<AiAppStore>();
        Assert.Equal("missing_key", (await r.Door(HttpMethod.Post, "/api/tools/v1/statement", new { }, noKey: true)).Code);
        Assert.Equal("invalid_key", (await r.Door(HttpMethod.Post, "/api/tools/v1/statement", new { }, key: "jos_ai_wrong")).Code);

        // the scope statements is its own: tools alone does not open the statement doors, statements alone does not open the old door
        await apps.SetScopesAsync(r.AiAppId, ["tools"], Ct);
        var noStatements = await r.Statement(r.SubB, "tools/list");
        Assert.Equal((HttpStatusCode.Forbidden, "scope_missing"), (noStatements.Status, noStatements.Code));
        await apps.SetScopesAsync(r.AiAppId, ["statements"], Ct);
        var oldDoor = await r.Door(HttpMethod.Post, "/api/tools/v1", new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        Assert.Equal("scope_missing", oldDoor.Body.GetProperty("error").GetProperty("data").GetProperty("code").GetString());
        await apps.SetScopesAsync(r.AiAppId, ["tools", "statements"], Ct);

        // client headers
        Assert.Equal("bad_client", (await r.Door(HttpMethod.Post, "/api/tools/v1/statement", new { }, client: "has space")).Code);
        Assert.Equal("bad_client", (await r.Door(HttpMethod.Post, "/api/tools/v1/statement", new { }, name: "")).Code);

        // a blocked key
        await apps.SetActiveAsync(r.AiAppId, false, Ct);
        Assert.Equal("app_blocked", (await r.Statement(r.SubB, "tools/list")).Code);
        await apps.SetActiveAsync(r.AiAppId, true, Ct);

        // the switch: off is off
        await r.Sp.GetRequiredService<McpSettings>().SetEnabledAsync(false, Ct);
        var off = await r.Statement(r.SubB, "tools/list");
        Assert.Equal((HttpStatusCode.ServiceUnavailable, "mcp_disabled"), (off.Status, off.Code));
        await r.Sp.GetRequiredService<McpSettings>().SetEnabledAsync(true, Ct);

        // wrong keys lock the address (20 a minute) before the key is compared: even the right key is then refused
        for (var i = 0; i < 25; i++) await r.Door(HttpMethod.Post, "/api/tools/v1/statement", new { }, key: "jos_ai_wrong" + i);
        var locked = await r.Statement(r.SubB, "tools/list");
        Assert.Equal((HttpStatusCode.TooManyRequests, "rate_limited"), (locked.Status, locked.Code));
    }

    [Fact]
    public async Task An_unknown_person_a_person_without_a_role_an_unconfirmed_one_an_unknown_or_revoked_app_and_the_AI_app_itself_all_get_the_same_404_and_make_no_client()
    {
        await using var r = await Rig.CreateAsync();
        var users = new UserStore(r.Db.Data);
        var stranger = await users.CreateAsync("bob", "x", Totp.NewSecret(), confirmed: true, [], replacePending: false, Ct);                      // confirmed, no role in Notes
        var strangerSub = await r.Db.ScalarAsync<Guid>("select oidc_sub from users where id = $1", stranger.Id);
        var pending = await users.CreateAsync("carl", "x", Totp.NewSecret(), confirmed: false, [], replacePending: false, Ct);                    // not confirmed
        var pendingSub = await r.Db.ScalarAsync<Guid>("select oidc_sub from users where id = $1", pending.Id);
        await r.Oidc.AssignAsync(r.Notes, pending.Id, "member");
        var links = r.Sp.GetRequiredService<AppLinkStore>();
        await links.SaveAsync("https://revoked.example.com", "Revoked", null, r.Notes.Id, "https://revoked.example.com/cb", null, Ct);
        await links.MarkRevokedAsync((await links.FindByOriginAsync("https://revoked.example.com", Ct))!.Id, Ct);

        var same = new List<Reply>
        {
            await r.Statement(Guid.NewGuid(), "save_item"),                                    // unknown person
            await r.Statement(strangerSub, "save_item"),                                       // a person without a role
            await r.Statement(pendingSub, "save_item"),                                        // an account that is not confirmed
            await r.Statement(r.SubB, "save_item", app: "https://unknown.example.com"),        // unknown app
            await r.Statement(r.SubB, "save_item", app: "https://revoked.example.com"),        // revoked app
            await r.Statement(r.SubB, "save_item", app: AiLinkKit.AiOrigin),                   // the AI app is no target
        };
        Assert.All(same, x => Assert.Equal(HttpStatusCode.NotFound, x.Status));
        Assert.Single(same.Select(x => x.Raw).Distinct());                                     // not one byte tells the causes apart
        Assert.Equal("not_found", same[0].Code);
        // the proposal door answers the same way, and nothing is made for any of them
        var propose = await r.Propose(strangerSub, "save_item", new { a = 1 });
        Assert.Equal(same[0].Raw, propose.Raw);
        Assert.Equal(0, await r.Db.ScalarAsync<long>("select count(*) from mcp_clients"));
        Assert.Equal(0, await r.Db.ScalarAsync<long>("select count(*) from tool_proposals"));
        // the owner is admin in every app without an assignment
        Assert.Equal(HttpStatusCode.Forbidden, (await r.Statement(r.OwnerSub, "save_item")).Status);          // a person, but level none
    }

    [Fact]
    public async Task Person_B_through_person_As_client_gives_person_mismatch_and_level_none_signs_nothing()
    {
        await using var r = await Rig.CreateAsync();
        // A (the owner) meets client c1 first: the client belongs to A, level none
        var none = await r.Statement(r.OwnerSub, "save_item");
        Assert.Equal((HttpStatusCode.Forbidden, "not_permitted"), (none.Status, none.Code));
        Assert.DoesNotContain("statement", none.Raw);
        Assert.Equal(r.OwnerSub, await r.Db.ScalarAsync<Guid>("select oidc_sub from users where id = (select user_id from mcp_clients where via_client = 'c1')"));
        // B names the same client: it is A's, never signed for B
        var mismatch = await r.Statement(r.SubB, "tools/list");
        Assert.Equal((HttpStatusCode.Forbidden, "person_mismatch"), (mismatch.Status, mismatch.Code));
        Assert.Equal((HttpStatusCode.Forbidden, "person_mismatch"), ((await r.Propose(r.SubB, "save_item", new { a = 1 })).Status, (await r.Propose(r.SubB, "save_item", new { a = 1 })).Code));
        // even at level propose for A, B gets nothing through it
        await r.LevelAsync(r.OwnerSub, "propose");
        Assert.Equal("person_mismatch", (await r.Statement(r.SubB, "tools/list")).Code);
        // B with a client of their own starts at none too: reads, methods and writes all refuse, and the refusal is in the history by name only
        foreach (var tool in new[] { "tools/list", "ping", "initialize", "save_item" })
            Assert.Equal("not_permitted", (await r.Statement(r.SubB, tool, client: "b1")).Code);
        var history = await r.Db.ScalarAsync<string>("select string_agg(result, ',') from mcp_audit");
        Assert.Contains("not_permitted", history);
        Assert.Contains("person_mismatch", history);
        // a blocked client is refused with its own code
        var b = await r.ClientAsync("b1");
        await r.Sp.GetRequiredService<McpClientStore>().SetActiveAsync(b.Id, false, Ct);
        Assert.Equal("client_blocked", (await r.Statement(r.SubB, "tools/list", client: "b1")).Code);
    }

    // ================================================================ the mode

    [Fact]
    public async Task The_mode_is_picked_by_JulOS_an_agent_is_never_freed_unless_the_person_trusts_it_the_kind_is_fixed_at_first_sight_and_a_missing_outside_counts_as_true()
    {
        await using var r = await Rig.CreateAsync();
        // level read: read for everything, whatever the call says
        await r.LevelAsync(r.SubB, "read", kind: "assistant");
        foreach (var kind in new[] { "agent", "assistant" })
            Assert.Equal("read", (await r.Statement(r.SubB, "save_item", kind: kind, outside: false)).Str("mode"));
        // level propose: an assistant is freed only with outside false, an agent is not
        var c = await r.LevelAsync(r.SubB, "propose", kind: "assistant");
        Assert.Equal("assistant", c.Kind);
        Assert.Equal("freed", (await r.Statement(r.SubB, "save_item", kind: "assistant", outside: false)).Str("mode"));
        Assert.Equal("read", (await r.Statement(r.SubB, "save_item", kind: "assistant", outside: true)).Str("mode"));
        Assert.Equal("read", (await r.Statement(r.SubB, "save_item", kind: "assistant", outside: null)).Str("mode"));             // missing = true
        Assert.Equal("read", (await r.Statement(r.SubB, "tools/list", kind: "assistant", outside: false)).Str("mode"));            // methods only read

        // an outside agent: the kind is fixed at first sight (the AI app cannot flip it by saying "assistant" later)
        await r.LevelAsync(r.SubB, "propose", kind: "agent", via: "agent-1");
        Assert.Equal("read", (await r.Statement(r.SubB, "save_item", kind: "assistant", outside: false, client: "agent-1")).Str("mode"));
        Assert.Equal("agent", (await r.ClientAsync("agent-1")).Kind);
        Assert.Equal("read", (await r.Statement(r.SubB, "save_item", kind: "agent", outside: false, client: "agent-1")).Str("mode"));

        // the person's trust switch (session, own client only): freed at once, and off takes effect at once
        var agent = await r.ClientAsync("agent-1");
        await r.GrantFactorAsync(r.CookieB);
        Assert.Equal(HttpStatusCode.NoContent, (await r.Session(HttpMethod.Put, $"/api/mcp/clients/{agent.Id}/trusted", r.CookieB)).StatusCode);
        Assert.Equal("freed", (await r.Statement(r.SubB, "save_item", client: "agent-1")).Str("mode"));
        Assert.Equal("read", (await r.Statement(r.SubB, "tools/list", client: "agent-1")).Str("mode"));
        Assert.Equal(HttpStatusCode.NoContent, (await r.Session(HttpMethod.Delete, $"/api/mcp/clients/{agent.Id}/trusted", r.CookieB)).StatusCode);       // no second factor to turn it off
        Assert.Equal("read", (await r.Statement(r.SubB, "save_item", client: "agent-1")).Str("mode"));
        // trust does nothing at level read, and nobody else can set it (404 for the owner/admin)
        await r.Sp.GetRequiredService<McpClientStore>().SetTrustedAsync(agent.Id, true, Ct);
        await r.Sp.GetRequiredService<McpClientStore>().SetAppLevelAsync(agent.Id, r.NotesLink.Id, "read", Ct);
        Assert.Equal("read", (await r.Statement(r.SubB, "save_item", client: "agent-1")).Str("mode"));
        Assert.Equal(HttpStatusCode.NotFound, (await r.Session(HttpMethod.Put, $"/api/mcp/clients/{agent.Id}/trusted", r.Oidc.Cookie)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await r.Session(HttpMethod.Delete, $"/api/mcp/clients/{agent.Id}/trusted", r.Oidc.Cookie)).StatusCode);
    }

    [Fact]
    public async Task The_statement_names_the_stored_origin_byte_for_byte_and_JulOS_hashes_the_arguments_itself()
    {
        await using var r = await Rig.CreateAsync();
        await r.LevelAsync(r.SubB, "read");
        // the request names the app in another case: the statement still says the stored form (what base compares), never what the request said
        var res = await r.Statement(r.SubB, "save_item", new { title = "a", n = 2, tags = new[] { "x", "y" } }, app: "https://NOTES.example.com:8443");
        Assert.Equal(HttpStatusCode.OK, res.Status);
        var claims = Payload(res.Str("statement")!);
        Assert.Equal(NotesOrigin, claims.GetProperty("aud").GetString());
        Assert.Equal("ai", claims.GetProperty("azp").GetString());
        Assert.Equal(r.SubB.ToString(), claims.GetProperty("sub").GetString());
        Assert.Equal("c1", claims.GetProperty("cli").GetProperty("id").GetString());
        Assert.Equal("save_item", claims.GetProperty("tool").GetString());
        Assert.Equal("read", claims.GetProperty("mode").GetString());
        Assert.False(claims.TryGetProperty("stp", out _));
        Assert.Equal(30, claims.GetProperty("exp").GetInt64() - claims.GetProperty("iat").GetInt64());
        Assert.Equal(ToolArgs.Fingerprint("""{"tags":["x","y"],"n":2,"title":"a"}"""), claims.GetProperty("args").GetString());            // JCS: the order of the names does not matter
        // the statement is signed with the published keys and its type is tool+jwt
        var keys = await r.Oidc.Keys.ValidationKeysAsync(Ct);
        var checkedToken = await new Microsoft.IdentityModel.JsonWebTokens.JsonWebTokenHandler().ValidateTokenAsync(res.Str("statement")!, new TokenValidationParameters { IssuerSigningKeys = keys, ValidAlgorithms = ["ES256"], ValidateIssuer = false, ValidateAudience = false, ValidateLifetime = false });
        Assert.True(checkedToken.IsValid);
        Assert.Equal("tool+jwt", new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(res.Str("statement")!).Typ);
        // two statements for the same call never share a jti
        Assert.NotEqual(claims.GetProperty("jti").GetString(), Payload((await r.Statement(r.SubB, "save_item", new { title = "a" })).Str("statement")!).GetProperty("jti").GetString());
        // no arguments and null arguments are {}
        var none = Payload((await r.Statement(r.SubB, "ping")).Str("statement")!).GetProperty("args").GetString();
        Assert.Equal(ToolArgs.Fingerprint("{}"), none);
        // numbers beyond what a double holds, a name twice (also in another case), and a lone surrogate are refused: nothing is signed
        foreach (var raw in new[] { """{"n":9007199254740993}""", """{"a":1,"A":2}""", """{"o":{"k":1,"k":2}}""", """{"s":"\ud800"}""", """{"\ud800":1}""", """{"o":{"\udc00":1}}""" })
        {
            var req = new HttpRequestMessage(HttpMethod.Post, "/api/tools/v1/statement") { Content = new StringContent($$"""{"sub":"{{r.SubB}}","app":"{{NotesOrigin}}","kind":"agent","tool":"save_item","arguments":{{raw}}}""", System.Text.Encoding.UTF8, "application/json") };
            req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", r.Key); req.Headers.Add("X-Tool-Client", "c1"); req.Headers.Add("X-Tool-Client-Name", "Claude Code");
            var bad = await r.Http.SendAsync(req, Ct);
            Assert.Equal(HttpStatusCode.BadRequest, bad.StatusCode);
            Assert.Contains("bad_args", await bad.Content.ReadAsStringAsync(Ct));
        }
        // a bad tool name, a missing sub, a kind JulOS does not know
        Assert.Equal("bad_request", (await r.Statement(r.SubB, "bad tool")).Code);
        Assert.Equal("bad_request", (await r.Statement(null, "save_item")).Code);
        Assert.Equal("bad_request", (await r.Statement(r.SubB, "save_item", kind: "root")).Code);
        // body caps: a body over 16 KB is refused before it is read in
        var big = await r.Door(HttpMethod.Post, "/api/tools/v1/statement", new { sub = r.SubB, app = NotesOrigin, kind = "agent", tool = "save_item", arguments = new { blob = new string('x', 20_000) } });
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, big.Status);
        var bigEnd = await r.Door(HttpMethod.Post, $"/api/tools/v1/proposals/{Guid.NewGuid()}/end", new { code = new string('a', 5000) });
        Assert.True(bigEnd.Status is HttpStatusCode.RequestEntityTooLarge or HttpStatusCode.NotFound);           // a client that is not ours is 404 before the body; a large body never gets read
    }

    // ================================================================ approvals

    [Fact]
    public async Task An_approval_runs_through_the_person_is_used_once_only_for_the_values_it_was_given_for_and_a_dangerous_one_carries_stp_after_a_fresh_second_factor()
    {
        await using var r = await Rig.CreateAsync();
        await r.LevelAsync(r.SubB, "propose");
        var args = new { title = "milk" };
        var id = await r.OpenRequestAsync(r.SubB, "save_item", args);
        // waiting: a statement with it is refused, never given at a lower mode
        var early = await r.Statement(r.SubB, "save_item", args, proposal: id);
        Assert.Equal((HttpStatusCode.Conflict, "approval_not_usable"), (early.Status, early.Code));
        // routine: Allow needs the session only (B has no second-factor grant)
        Assert.Equal(HttpStatusCode.OK, (await r.Approve(r.CookieB, id, args)).StatusCode);
        // other values or another tool: refused, and the approval is not used up by them
        Assert.Equal("approval_not_usable", (await r.Statement(r.SubB, "save_item", new { title = "beer" }, proposal: id)).Code);
        Assert.Equal("approval_not_usable", (await r.Statement(r.SubB, "delete_item", args, proposal: id)).Code);
        await r.LevelAsync(r.SubB, "propose", via: "c-other");
        Assert.Equal("approval_not_usable", (await r.Statement(r.SubB, "save_item", args, proposal: id, client: "c-other")).Code);       // another client of the same person: its approval is not this one
        var ok = await r.Statement(r.SubB, "save_item", args, proposal: id);
        Assert.Equal(HttpStatusCode.OK, ok.Status);
        Assert.Equal("approved", ok.Str("mode"));
        Assert.False(Payload(ok.Str("statement")!).TryGetProperty("stp", out _));                                  // routine: no second factor, no stp
        Assert.Equal("approval_not_usable", (await r.Statement(r.SubB, "save_item", args, proposal: id)).Code);    // once
        // the agent reports the end: done
        Assert.Equal(HttpStatusCode.NoContent, (await r.Door(HttpMethod.Post, $"/api/tools/v1/proposals/{id}/end", new { code = "ok" })).Status);
        Assert.Equal("done", (await r.Door(HttpMethod.Get, $"/api/tools/v1/proposals/{id}")).Str("state"));
        Assert.Equal(HttpStatusCode.NoContent, (await r.Door(HttpMethod.Post, $"/api/tools/v1/proposals/{id}/end", new { code = "failed" })).Status);       // a second end is a no-op
        Assert.Equal("done", (await r.Door(HttpMethod.Get, $"/api/tools/v1/proposals/{id}")).Str("state"));
        Assert.Equal("bad_request", (await r.Door(HttpMethod.Post, $"/api/tools/v1/proposals/{id}/end", new { code = "Bad Code!" })).Code);
        Assert.True(await r.Db.ScalarAsync<bool>("select args_sealed is null from tool_proposals where id = $1", id));

        // dangerous: Allow needs a fresh second factor (a 403 with the code the page already handles, the row stays waiting), then the statement carries stp
        var dangerous = new { id = "x1" };
        var did = await r.OpenRequestAsync(r.SubB, "delete_item", dangerous, danger: "dangerous");
        var refused = await r.Approve(r.CookieB, did, dangerous);
        Assert.Equal(HttpStatusCode.Forbidden, refused.StatusCode);
        Assert.Equal("step_up_required", (await Json(refused)).GetProperty("code").GetString());
        Assert.Equal("waiting", await r.Db.ScalarAsync<string>("select state from tool_proposals where id = $1", did));
        // a wrong fingerprint is refused BEFORE the factor is used: it costs none
        await r.GrantFactorAsync(r.CookieB);
        Assert.Equal(HttpStatusCode.Conflict, (await r.Approve(r.CookieB, did, new { id = "other" })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await r.Approve(r.CookieB, did, dangerous)).StatusCode);                  // the grant was still there
        var stp = await r.Statement(r.SubB, "delete_item", dangerous, proposal: did);
        Assert.True(Payload(stp.Str("statement")!).GetProperty("stp").GetBoolean());
        Assert.Equal("approved", stp.Str("mode"));
        // the factor is used up by one Allow: the next dangerous request needs a new one
        var d2 = await r.OpenRequestAsync(r.SubB, "delete_item", new { id = "x2" }, danger: "dangerous");
        Assert.Equal(HttpStatusCode.Forbidden, (await r.Approve(r.CookieB, d2, new { id = "x2" })).StatusCode);
        // a request relayed as critical is refused; so is any other word
        Assert.Equal("critical_refused", (await r.Propose(r.SubB, "format_disk", new { a = 1 }, danger: "critical")).Code);
        Assert.Equal("bad_request", (await r.Propose(r.SubB, "format_disk", new { a = 1 }, danger: "whatever")).Code);
    }

    [Fact]
    public async Task Asking_again_for_the_same_values_gives_the_same_request_and_no_second_push_and_a_read_client_may_not_ask_at_all()
    {
        await using var r = await Rig.CreateAsync();
        await r.LevelAsync(r.SubB, "read");
        Assert.Equal("not_permitted", (await r.Propose(r.SubB, "save_item", new { a = 1 })).Code);                  // level read: no proposal
        await r.LevelAsync(r.SubB, "propose");
        var first = await r.Propose(r.SubB, "save_item", new { a = 1 });
        Assert.Equal(HttpStatusCode.Created, first.Status);
        Assert.Equal("waiting", first.Str("state"));
        Assert.Contains(first.Str("notified"), new[] { "push", "none", "held", "dropped" });
        var again = await r.Propose(r.SubB, "save_item", new { a = 1 });
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.Equal(first.Str("proposal"), again.Str("proposal"));
        Assert.Equal(1, await r.Db.ScalarAsync<long>("select count(*) from tool_proposals"));
        // too many waiting: 429 with its code (the sixth for this client)
        for (var i = 0; i < 4; i++) Assert.Equal(HttpStatusCode.Created, (await r.Propose(r.SubB, "save_item", new { a = 10 + i })).Status);
        var limit = await r.Propose(r.SubB, "save_item", new { a = 99 });
        Assert.Equal((HttpStatusCode.TooManyRequests, "too_many_waiting"), (limit.Status, limit.Code));
    }

    [Fact]
    public async Task Only_the_own_person_sees_or_decides_a_request_another_person_and_the_admin_get_404_and_the_key_door_only_its_own_client()
    {
        await using var r = await Rig.CreateAsync();
        await r.LevelAsync(r.SubB, "propose");
        var args = new { title = "private" };
        var id = await r.OpenRequestAsync(r.SubB, "save_item", args);
        // the owner is admin of Notes and of everything: still 404 on every route, even with a fresh factor
        await r.GrantFactorAsync(r.Oidc.Cookie);
        foreach (var (m, url, body) in new (HttpMethod, string, object?)[]
        {
            (HttpMethod.Get, $"/api/mcp/approvals/{id}", null), (HttpMethod.Post, $"/api/mcp/approvals/{id}/approve", new { fingerprint = ToolArgs.Fingerprint(JsonSerializer.Serialize(args)) }), (HttpMethod.Post, $"/api/mcp/approvals/{id}/deny", new { stop = true }),
        })
            Assert.Equal(HttpStatusCode.NotFound, (await r.Session(m, url, r.Oidc.Cookie, body)).StatusCode);
        var ownersList = await Json(await r.Session(HttpMethod.Get, "/api/mcp/approvals", r.Oidc.Cookie));
        Assert.Equal(0, ownersList.GetProperty("open").GetArrayLength());
        Assert.Equal("waiting", await r.Db.ScalarAsync<string>("select state from tool_proposals where id = $1", id));
        // B sees it, with the values exactly as they would be sent, the fingerprint and the relayed texts; the list has no values
        var list = await r.Session(HttpMethod.Get, "/api/mcp/approvals", r.CookieB);
        Assert.DoesNotContain("private", await list.Content.ReadAsStringAsync(Ct));
        var detail = await Json(await r.Session(HttpMethod.Get, $"/api/mcp/approvals/{id}", r.CookieB));
        Assert.Equal("""{"title":"private"}""", detail.GetProperty("values").GetString());
        Assert.Equal(ToolArgs.Fingerprint("""{"title":"private"}"""), detail.GetProperty("approval").GetProperty("fingerprint").GetString());
        Assert.Equal("It will add one item.", detail.GetProperty("preview").GetString());
        Assert.False(detail.GetProperty("needsSecondFactor").GetBoolean());
        // the key door: another client of the same key gets 404 for the request, also for its values, end and gone
        await r.LevelAsync(r.SubB, "propose", via: "c2");
        foreach (var (m, p, body) in new (HttpMethod, string, object?)[] { (HttpMethod.Get, $"/api/tools/v1/proposals/{id}", null), (HttpMethod.Post, $"/api/tools/v1/proposals/{id}/end", new { code = "ok" }),
            (HttpMethod.Post, $"/api/tools/v1/proposals/{id}/gone", null), (HttpMethod.Post, $"/api/tools/v1/proposals/{id}/values", null) })
            Assert.Equal(HttpStatusCode.NotFound, (await r.Door(m, p, body, client: "c2")).Status);
        Assert.Equal("waiting", await r.Db.ScalarAsync<string>("select state from tool_proposals where id = $1", id));
        Assert.Equal(HttpStatusCode.OK, (await r.Door(HttpMethod.Get, $"/api/tools/v1/proposals/{id}")).Status);
        // and no key reaches the person's routes (no cookie: the session guard)
        foreach (var url in new[] { "/api/mcp/approvals", $"/api/mcp/approvals/{id}" })
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url); req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", r.Key); req.Headers.Add("X-Tool-Client", "c1");
            Assert.Equal(HttpStatusCode.Unauthorized, (await r.Http.SendAsync(req, Ct)).StatusCode);
        }
        var post = Req(HttpMethod.Post, $"/api/mcp/approvals/{id}/deny", null, new { }); post.Headers.Authorization = new AuthenticationHeaderValue("Bearer", r.Key);
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.Http.SendAsync(post, Ct)).StatusCode);
    }

    [Fact]
    public async Task Deny_needs_no_factor_and_with_stop_sets_the_client_to_read_and_cancels_its_other_requests_and_a_late_Allow_after_a_lowered_level_or_a_second_tap_is_refused()
    {
        await using var r = await Rig.CreateAsync();
        await r.LevelAsync(r.SubB, "propose");
        var a = await r.OpenRequestAsync(r.SubB, "save_item", new { n = 1 });
        var b = await r.OpenRequestAsync(r.SubB, "save_item", new { n = 2 });
        var other = await r.OpenRequestAsync(r.SubB, "save_item", new { n = 3 }, danger: "dangerous");
        // approve twice
        Assert.Equal(HttpStatusCode.OK, (await r.Approve(r.CookieB, b, new { n = 2 })).StatusCode);
        var twice = await r.Approve(r.CookieB, b, new { n = 2 });
        Assert.Equal((HttpStatusCode.Conflict, "not_waiting"), (twice.StatusCode, (await Json(twice)).GetProperty("code").GetString()));
        // deny with stop: no factor, the client drops to read for this app, the others are cancelled, values wiped
        var deny = await r.Session(HttpMethod.Post, $"/api/mcp/approvals/{a}/deny", r.CookieB, new { stop = true });
        Assert.Equal(HttpStatusCode.NoContent, deny.StatusCode);
        Assert.Equal("read", (await r.ClientAsync()).AppLevel(r.NotesLink.Id));
        Assert.Equal(new[] { "cancelled", "cancelled", "denied" }, (await r.Db.ScalarAsync<string>("select string_agg(state, ',' order by state) from tool_proposals")).Split(','));
        Assert.Equal(0, await r.Db.ScalarAsync<long>("select count(*) from tool_proposals where args_sealed is not null"));
        // the approved one was cancelled with the level: its statement is refused (level read, and the row is gone)
        Assert.Equal("approval_not_usable", (await r.Statement(r.SubB, "save_item", new { n = 2 }, proposal: b)).Code);
        Assert.Equal(HttpStatusCode.Conflict, (await r.Session(HttpMethod.Post, $"/api/mcp/approvals/{other}/deny", r.CookieB, new { })).StatusCode);          // already ended: not open
        // a late Allow on a request that waits while the level drops (here: set to read by hand without the cancel) is refused with level_changed
        await r.Sp.GetRequiredService<McpClientStore>().SetAppLevelAsync((await r.ClientAsync()).Id, r.NotesLink.Id, "propose", Ct);
        var late = await r.OpenRequestAsync(r.SubB, "save_item", new { n = 4 });
        await r.Sp.GetRequiredService<McpClientStore>().SetAppLevelAsync((await r.ClientAsync()).Id, r.NotesLink.Id, "read", Ct);
        var lateApprove = await r.Approve(r.CookieB, late, new { n = 4 });
        Assert.Equal((HttpStatusCode.Conflict, "level_changed"), (lateApprove.StatusCode, (await Json(lateApprove)).GetProperty("code").GetString()));
        // a blocked client: client_inactive
        await r.Sp.GetRequiredService<McpClientStore>().SetAppLevelAsync((await r.ClientAsync()).Id, r.NotesLink.Id, "propose", Ct);
        await r.Sp.GetRequiredService<McpClientStore>().SetActiveAsync((await r.ClientAsync()).Id, false, Ct);
        Assert.Equal(HttpStatusCode.Conflict, (await r.Approve(r.CookieB, late, new { n = 4 })).StatusCode);
    }

    [Fact]
    public async Task The_levels_route_sets_none_read_or_propose_only_for_apps_the_person_holds_a_role_in_and_lowering_cancels_open_requests_and_a_waiting_one_never_expires_but_an_unused_approval_does()
    {
        await using var r = await Rig.CreateAsync();
        await r.Statement(r.SubB, "tools/list");                                       // the client exists, level none
        var client = await r.ClientAsync();
        await r.GrantFactorAsync(r.CookieB);                                           // a change of levels needs the second factor (the generic rule for PUT /api/mcp)
        var url = $"/api/mcp/clients/{client.Id}/apps/{r.NotesLink.Id}";
        Assert.Equal(HttpStatusCode.NoContent, (await r.Session(HttpMethod.Put, url, r.CookieB, new { level = "propose" })).StatusCode);
        Assert.Equal("propose", (await r.ClientAsync()).AppLevel(r.NotesLink.Id));
        Assert.Equal(HttpStatusCode.BadRequest, (await r.Session(HttpMethod.Put, url, r.CookieB, new { level = "critical" })).StatusCode);
        // the state lists the apps B holds a role in, the client's kind, trust and levels
        var state = await Json(await r.Session(HttpMethod.Get, "/api/mcp", r.CookieB));
        Assert.Equal("Notes", state.GetProperty("appOptions")[0].GetProperty("name").GetString());
        Assert.Equal("propose", state.GetProperty("clients")[0].GetProperty("apps")[0].GetProperty("level").GetString());
        Assert.False(state.GetProperty("clients")[0].GetProperty("trusted").GetBoolean());
        // an app B has no role in is not there; another person's client is not there
        var links = r.Sp.GetRequiredService<AppLinkStore>();
        var secret = await r.Oidc.AddAppAsync("Secret");
        var secretLink = await links.SaveAsync("https://secret.example.com", "Secret", null, secret.Id, "https://secret.example.com/cb", null, Ct);
        Assert.Equal(HttpStatusCode.NotFound, (await r.Session(HttpMethod.Put, $"/api/mcp/clients/{client.Id}/apps/{secretLink.Id}", r.CookieB, new { level = "read" })).StatusCode);
        await r.GrantFactorAsync(r.Oidc.Cookie);
        Assert.Equal(HttpStatusCode.NotFound, (await r.Session(HttpMethod.Put, url, r.Oidc.Cookie, new { level = "none" })).StatusCode);
        Assert.Equal("propose", (await r.ClientAsync()).AppLevel(r.NotesLink.Id));

        // a waiting request never expires (owner's decision 4), however long
        var id = await r.OpenRequestAsync(r.SubB, "save_item", new { n = 1 });
        r.Time.Advance(TimeSpan.FromDays(3));
        await r.Sp.GetRequiredService<ToolProposalStore>().TickAsync(Ct);
        Assert.Equal("waiting", await r.Db.ScalarAsync<string>("select state from tool_proposals where id = $1", id));
        Assert.Equal(HttpStatusCode.OK, (await r.Approve(r.CookieB, id, new { n = 1 })).StatusCode);                // still approvable after three days
        // after Allow it must be used within 5 minutes, or it expires and the sheet says "Not run"
        r.Time.Advance(TimeSpan.FromMinutes(6));
        await r.Sp.GetRequiredService<ToolProposalStore>().TickAsync(Ct);
        Assert.Equal("expired", await r.Db.ScalarAsync<string>("select state from tool_proposals where id = $1", id));
        Assert.Equal("approval_not_usable", (await r.Statement(r.SubB, "save_item", new { n = 1 }, proposal: id)).Code);

        // lowering the level cancels what waits and what is approved
        var w = await r.OpenRequestAsync(r.SubB, "save_item", new { n = 2 });
        await r.GrantFactorAsync(r.CookieB);
        Assert.Equal(HttpStatusCode.NoContent, (await r.Session(HttpMethod.Put, url, r.CookieB, new { level = "read" })).StatusCode);
        Assert.Equal("cancelled", await r.Db.ScalarAsync<string>("select state from tool_proposals where id = $1", w));
    }

    // ================================================================ the agent is gone

    [Fact]
    public async Task An_agent_that_stopped_waiting_is_marked_gone_Allow_still_runs_it_and_the_worker_gets_the_approved_values_once_then_they_are_wiped()
    {
        await using var r = await Rig.CreateAsync();
        await r.LevelAsync(r.SubB, "propose");
        var args = new { title = "run me later", n = 3 };
        var id = await r.OpenRequestAsync(r.SubB, "save_item", args);
        // not gone, not approved: no values
        Assert.Equal("values_not_available", (await r.Door(HttpMethod.Post, $"/api/tools/v1/proposals/{id}/values")).Code);
        Assert.Equal(HttpStatusCode.NoContent, (await r.Door(HttpMethod.Post, $"/api/tools/v1/proposals/{id}/gone")).Status);
        var gone = await r.Door(HttpMethod.Get, $"/api/tools/v1/proposals/{id}");
        Assert.True(gone.Body.GetProperty("gone").GetBoolean());
        Assert.Equal("waiting", gone.Str("state"));
        Assert.DoesNotContain("title", gone.Raw);                                                                    // the state never carries values
        // the sheet says "gone"
        Assert.True((await Json(await r.Session(HttpMethod.Get, $"/api/mcp/approvals/{id}", r.CookieB))).GetProperty("approval").GetProperty("gone").GetBoolean());
        Assert.Equal("values_not_available", (await r.Door(HttpMethod.Post, $"/api/tools/v1/proposals/{id}/values")).Code);      // gone but still waiting
        // Allow on a gone request still approves exactly those values
        Assert.Equal(HttpStatusCode.OK, (await r.Approve(r.CookieB, id, args)).StatusCode);
        var state = await r.Door(HttpMethod.Get, $"/api/tools/v1/proposals/{id}");
        Assert.Equal("approved", state.Str("state"));
        Assert.True(state.Body.TryGetProperty("usableUntil", out _));
        // the worker: its own client only, once, and the values come back exactly
        Assert.Equal(HttpStatusCode.NotFound, (await r.Door(HttpMethod.Post, $"/api/tools/v1/proposals/{id}/values", client: "someone-else")).Status);
        var values = await r.Door(HttpMethod.Post, $"/api/tools/v1/proposals/{id}/values");
        Assert.Equal(HttpStatusCode.OK, values.Status);
        Assert.Equal("save_item", values.Str("tool"));
        Assert.Equal(ToolArgs.Fingerprint(JsonSerializer.Serialize(args)), ToolArgs.Fingerprint(values.Body.GetProperty("arguments").GetRawText()));
        Assert.Equal("values_not_available", (await r.Door(HttpMethod.Post, $"/api/tools/v1/proposals/{id}/values")).Code);      // for that one use only
        Assert.True(await r.Db.ScalarAsync<bool>("select args_sealed is null from tool_proposals where id = $1", id));
        // the statement that follows (the worker hashes the values it got) is approved, and the end code lands in the state
        var stmt = await r.Statement(r.SubB, "save_item", values.Body.GetProperty("arguments"), proposal: id);
        Assert.Equal("approved", stmt.Str("mode"));
        await r.Door(HttpMethod.Post, $"/api/tools/v1/proposals/{id}/end", new { code = "ok" });
        Assert.Equal("done", (await Json(await r.Session(HttpMethod.Get, $"/api/mcp/approvals/{id}", r.CookieB))).GetProperty("approval").GetProperty("state").GetString());

        // asking again with the same values from a new call clears "gone" (the agent waits again); a request that was never approved gives no values
        var second = await r.OpenRequestAsync(r.SubB, "save_item", new { n = 9 });
        await r.Door(HttpMethod.Post, $"/api/tools/v1/proposals/{second}/gone");
        await r.OpenRequestAsync(r.SubB, "save_item", new { n = 9 });
        Assert.False((await r.Door(HttpMethod.Get, $"/api/tools/v1/proposals/{second}")).Body.GetProperty("gone").GetBoolean());
        // an approved request that is not gone gives no values at the door
        var live = await r.OpenRequestAsync(r.SubB, "save_item", new { n = 10 });
        await r.Approve(r.CookieB, live, new { n = 10 });
        Assert.Equal("values_not_available", (await r.Door(HttpMethod.Post, $"/api/tools/v1/proposals/{live}/values")).Code);
    }

    [Fact]
    public async Task The_state_is_a_long_poll_that_returns_when_the_person_decides_and_never_carries_values()
    {
        await using var r = await Rig.CreateAsync();
        await r.LevelAsync(r.SubB, "propose");
        var id = await r.OpenRequestAsync(r.SubB, "save_item", new { n = 1 });
        // wait=0 answers at once; a decision during a wait ends it early (the wait re-reads every 2 s, so a short one)
        Assert.Equal("waiting", (await r.Door(HttpMethod.Get, $"/api/tools/v1/proposals/{id}?wait=0")).Str("state"));
        var waiting = r.Door(HttpMethod.Get, $"/api/tools/v1/proposals/{id}?wait=25");
        await Task.Delay(300, Ct);
        await r.Session(HttpMethod.Post, $"/api/mcp/approvals/{id}/deny", r.CookieB, new { });
        var done = await waiting;
        Assert.Equal("denied", done.Str("state"));
        Assert.DoesNotContain("save_item", done.Raw);
        // a wait above 25 is clamped (it is answered, not refused)
        Assert.Equal(HttpStatusCode.OK, (await r.Door(HttpMethod.Get, $"/api/tools/v1/proposals/{id}?wait=999")).Status);
    }

    // ================================================================ nothing private

    [Fact]
    public async Task No_value_reaches_the_push_the_history_the_audit_or_a_log_and_the_values_are_sealed_in_the_row()
    {
        await using var r = await Rig.CreateAsync();
        await r.LevelAsync(r.SubB, "propose");
        const string marker = "MARKER-VALUE-4711";
        var args = new { title = marker };
        var id = await r.OpenRequestAsync(r.SubB, "save_item", args, danger: "dangerous");
        await r.GrantFactorAsync(r.CookieB);
        await r.Approve(r.CookieB, id, args);
        var stmt = await r.Statement(r.SubB, "save_item", args, proposal: id);
        await r.Door(HttpMethod.Post, $"/api/tools/v1/proposals/{id}/end", new { code = "ok" });
        Assert.DoesNotContain(marker, stmt.Raw.Replace(stmt.Str("statement")!, ""));
        // every text column of the history and the audit, and the rows of the requests themselves (the relayed preview and reason are not values)
        foreach (var table in new[] { "mcp_audit", "security_audit", "tool_proposals", "mcp_clients", "mcp_client_apps", "alert_log" })
        {
            var dump = await r.Db.ScalarAsync<string>($"select coalesce(string_agg(t::text, ' '), '') from {table} t");
            Assert.DoesNotContain(marker, dump);
        }
        // the push payload: names and codes only
        var payload = System.Text.Encoding.UTF8.GetString(PushPayload.BuildAsk("Notes", "über die KI-App: Claude Code", "save_item", id, 2));
        Assert.DoesNotContain(marker, payload);
        using var doc = JsonDocument.Parse(payload);
        Assert.Equal(["a", "c", "id", "n", "t"], doc.RootElement.GetProperty("ask").EnumerateObject().Select(p => p.Name).Order().ToArray());
        Assert.Equal(2, doc.RootElement.GetProperty("ask").GetProperty("n").GetInt32());
        // the history says what happened by name and code
        var mcp = await r.Db.ScalarAsync<string>("select string_agg(tool || ':' || result, ',') from mcp_audit");
        Assert.Contains("save_item:propose:waiting", mcp);
        Assert.Contains("save_item:stmt:approved", mcp);
        var audit = await r.Db.ScalarAsync<string>("select string_agg(event, ',') from security_audit");
        Assert.Contains("tool.approve", audit);
    }

    [Fact]
    public async Task The_quiet_hours_hold_the_push_and_the_minute_worker_sends_it_when_they_end()
    {
        await using var r = await Rig.CreateAsync();
        await r.LevelAsync(r.SubB, "propose");
        var hour = r.Time.GetUtcNow().Hour;
        await r.Sp.GetRequiredService<PushStore>().SaveSettingsAsync(r.UserB, new AlertSettings(Quiet: true, QuietFrom: hour, QuietTo: (hour + 2) % 24, ZoneOffset: 0), Ct);
        var held = await r.Propose(r.SubB, "save_item", new { n = 1 });
        Assert.Equal("held", held.Str("notified"));
        Assert.Equal("held", await r.Db.ScalarAsync<string>("select notified from tool_proposals"));
        var worker = r.Sp.GetServices<Microsoft.Extensions.Hosting.IHostedService>().OfType<JulOS.Frontend.Mcp.ToolProposalWorker>().Single();
        await worker.TickAsync(Ct);
        Assert.Equal("held", await r.Db.ScalarAsync<string>("select notified from tool_proposals"));               // still night: nothing goes out
        r.Time.Advance(TimeSpan.FromHours(3));
        await worker.TickAsync(Ct);
        Assert.Equal("none", await r.Db.ScalarAsync<string>("select notified from tool_proposals"));               // morning: sent (this person has no device, so "none")
        // the request itself waited the whole time and is still open
        Assert.Equal("waiting", await r.Db.ScalarAsync<string>("select state from tool_proposals"));
    }

    // ================================================================ the guard

    [Fact]
    public void Only_the_exact_key_paths_skip_the_session_and_a_prefix_or_another_method_never_does()
    {
        var id = Guid.NewGuid();
        var open = new (string, string)[]
        {
            ("POST", "/api/tools/v1/statement"), ("POST", "/api/tools/v1/proposals"), ("GET", $"/api/tools/v1/proposals/{id}"),
            ("POST", $"/api/tools/v1/proposals/{id}/end"), ("POST", $"/api/tools/v1/proposals/{id}/gone"), ("POST", $"/api/tools/v1/proposals/{id}/values"),
        };
        foreach (var (m, p) in open) Assert.True(JulOS.Frontend.Mcp.McpStatementDoor.IsKeyPath(m, new PathString(p)), m + " " + p);
        var closed = new (string, string)[]
        {
            ("GET", "/api/tools/v1/statement"), ("PUT", "/api/tools/v1/statement"), ("GET", "/api/tools/v1/proposals"), ("DELETE", $"/api/tools/v1/proposals/{id}"), ("POST", $"/api/tools/v1/proposals/{id}"),
            ("GET", $"/api/tools/v1/proposals/{id}/end"), ("GET", $"/api/tools/v1/proposals/{id}/values"), ("POST", $"/api/tools/v1/proposals/{id}/approve"), ("POST", $"/api/tools/v1/proposals/{id}/end/x"),
            ("POST", "/api/tools/v1/statement/"), ("POST", "/api/tools/v1/Statement"), ("POST", "/api/tools/v1/anything"), ("POST", "/api/tools/v1/proposals/not-a-guid/end"), ("GET", "/api/tools/v1/proposals/not-a-guid"),
            ("POST", "/api/tools/v1x/statement"), ("POST", "/api/tools/v1/proposals/" + id + "//end"), ("POST", $"/api/mcp/approvals/{id}/approve"), ("GET", "/api/mcp/approvals"), ("PUT", $"/api/mcp/clients/{id}/trusted"),
        };
        foreach (var (m, p) in closed) Assert.False(JulOS.Frontend.Mcp.McpStatementDoor.IsKeyPath(m, new PathString(p)), m + " " + p);
    }

    [Fact]
    public async Task The_approval_routes_all_need_a_session_and_deny_and_untrust_are_the_only_ones_without_a_fresh_second_factor_by_the_generic_rule()
    {
        // the policy table: Allow handles its factor itself (dangerous only); deny and "stop trusting" are the safe direction; levels and trusting need the factor
        Assert.False(JulOS.Frontend.Auth.StepUpPolicy.Requires("POST", "/api/mcp/approvals/x/approve"));
        Assert.False(JulOS.Frontend.Auth.StepUpPolicy.Requires("POST", "/api/mcp/approvals/x/deny"));
        Assert.False(JulOS.Frontend.Auth.StepUpPolicy.Requires("DELETE", "/api/mcp/clients/x/trusted"));
        Assert.True(JulOS.Frontend.Auth.StepUpPolicy.Requires("PUT", "/api/mcp/clients/x/trusted"));
        Assert.True(JulOS.Frontend.Auth.StepUpPolicy.Requires("PUT", "/api/mcp/clients/x/apps/y"));
        await using var r = await Rig.CreateAsync();
        // without a cookie every one of them is 401 (the guard), also with the AI app's key in the header
        var id = Guid.NewGuid();
        foreach (var (m, url) in new[] { (HttpMethod.Get, "/api/mcp/approvals"), (HttpMethod.Get, $"/api/mcp/approvals/{id}"), (HttpMethod.Post, $"/api/mcp/approvals/{id}/approve"), (HttpMethod.Post, $"/api/mcp/approvals/{id}/deny"),
            (HttpMethod.Put, $"/api/mcp/clients/{id}/apps/{id}"), (HttpMethod.Put, $"/api/mcp/clients/{id}/trusted"), (HttpMethod.Delete, $"/api/mcp/clients/{id}/trusted") })
        {
            var req = Req(m, url, null, m == HttpMethod.Get || m == HttpMethod.Delete ? null : new { }); req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", r.Key);
            Assert.Equal(HttpStatusCode.Unauthorized, (await r.Http.SendAsync(req, Ct)).StatusCode);
        }
    }
}
