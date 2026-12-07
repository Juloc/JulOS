using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using Microsoft.Extensions.DependencyInjection;
using static JulOS.Backend.Tests.ApiKit;

namespace JulOS.Backend.Tests;

/// <summary>
/// The install link (docs/SCOPE-HUB.md "5.2 install link"), through the real middleware and database: the Docker app's key with apps.install asks for a code, a new app exchanges it with its origin.
/// Single use, expiry, wrong origin, replay, hash-only storage, scope cap, no code or key in the audit.
/// </summary>
public sealed class AppInstallTests
{
    private const string Origin = "https://todo.example";

    private static async Task<string> DockerKeyAsync(OidcRig rig, bool install = true)
    {
        var apps = rig.Server.Services.GetRequiredService<AiAppStore>();
        var (made, key) = await apps.CreateAsync("Docker app", [], TestContext.Current.CancellationToken);
        if (install) await apps.SetScopesAsync(made!.Id, ["apps.install"], TestContext.Current.CancellationToken);
        return key!;
    }

    private static Task<HttpResponseMessage> Issue(OidcRig rig, string? key, object? body = null)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/apps/install-code") { Content = JsonContent.Create(body ?? Wish()) };
        if (key is not null) req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
        return rig.Http.SendAsync(req, TestContext.Current.CancellationToken);
    }

    private static Dictionary<string, object?> Wish(string want = "signin,tools", string origin = Origin, string name = "Todo") => new()
    {
        ["name"] = name, ["origin"] = origin, ["want"] = want,
        ["signin_redirect"] = origin + "/cb", ["signin_post_logout"] = origin + "/bye", ["signin_roles"] = "member,viewer",
    };

    private static Task<HttpResponseMessage> Exchange(OidcRig rig, string? code, string? origin = Origin)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/connect/token") { Content = JsonContent.Create(new Dictionary<string, string?> { ["grant"] = "install", ["code"] = code, ["origin"] = origin }) };
        return rig.Http.SendAsync(req, TestContext.Current.CancellationToken);
    }

    private static async Task<string> CodeAsync(OidcRig rig, string key, object? body = null)
    {
        var res = await Issue(rig, key, body);
        Assert.True(res.StatusCode == HttpStatusCode.OK, res.StatusCode + " " + await res.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return (await Json(res)).GetProperty("code").GetString()!;
    }

    private static async Task<string> ErrCode(HttpResponseMessage r) => (await Json(r)).GetProperty("error").GetProperty("code").GetString()!;

    [Fact]
    public async Task An_install_code_is_exchanged_once_for_the_key_scopes_and_sign_in_client_and_nothing_is_stored_or_audited_in_clear()
    {
        await using var rig = await AppLinkTests.Start();
        var docker = await DockerKeyAsync(rig);
        var code = await CodeAsync(rig, docker);
        Assert.StartsWith("jos_inst_", code);
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from app_install_codes where hash = $1", OidcRules.Hash(code)));      // only the hash

        var ex = await Exchange(rig, code);
        Assert.Equal(HttpStatusCode.OK, ex.StatusCode);
        Assert.Equal("no-store", ex.Headers.CacheControl?.ToString());
        var t = await Json(ex);
        var key = t.GetProperty("key").GetString()!;
        var secret = t.GetProperty("signin").GetProperty("clientSecret").GetString()!;
        Assert.StartsWith("jos_ai_", key);
        Assert.Equal(["signin", "tools"], t.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray());
        Assert.Equal("http://localhost", t.GetProperty("base").GetString());
        Assert.Equal("http://localhost", t.GetProperty("signin").GetProperty("issuer").GetString());      // the issuer is the JulOS origin, as in the connect answer
        Assert.False(string.IsNullOrEmpty(t.GetProperty("signin").GetProperty("clientId").GetString()));
        Assert.Equal(HttpStatusCode.OK, await AppLinkTests.Probe(rig, key));                       // the key works
        Assert.Equal("member,viewer", await rig.Db.ScalarAsync<string>("select array_to_string(roles, ',') from oidc_apps where client_id = $1", t.GetProperty("signin").GetProperty("clientId").GetString()!));

        var dump = await AppLinkTests.DumpAsync(rig);
        foreach (var plain in new[] { code, key, secret }) Assert.DoesNotContain(plain, dump);
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from security_audit where event = 'app.install.issue'"));
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from security_audit where event = 'app.connect.done'"));
    }

    [Fact]
    public async Task Without_the_scope_or_with_a_wrong_or_missing_key_nothing_is_issued()
    {
        await using var rig = await AppLinkTests.Start();
        Assert.Equal(HttpStatusCode.Unauthorized, (await Issue(rig, null)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await Issue(rig, "jos_ai_nonsense")).StatusCode);
        var plain = await DockerKeyAsync(rig, install: false);
        var res = await Issue(rig, plain);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
        Assert.Equal("scope_missing", await ErrCode(res));
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from app_install_codes"));
    }

    [Fact]
    public async Task The_scope_is_given_only_by_the_install_field_survives_a_save_of_the_ticks_and_a_connect_never_asks_for_it()
    {
        await using var rig = await AppLinkTests.Start();
        var apps = rig.Server.Services.GetRequiredService<AiAppStore>();
        var key = await DockerKeyAsync(rig, install: false);
        var id = (await apps.FindByKeyAsync(key, TestContext.Current.CancellationToken))!.Id;
        await AppLinkTests.Fresh(rig, true);
        // naming it in the ticks does nothing
        var tick = await rig.Http.SendAsync(Req(HttpMethod.Put, "/api/ai/apps/" + id, rig.Cookie, new { scopes = new[] { "apps.install", "tools" } }), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, tick.StatusCode);
        Assert.Equal("tools", await rig.Db.ScalarAsync<string>("select array_to_string(scopes, ',') from ai_apps where id = $1", id));
        await AppLinkTests.Fresh(rig, true);
        var on = await rig.Http.SendAsync(Req(HttpMethod.Put, "/api/ai/apps/" + id, rig.Cookie, new { scopes = new[] { "tools" }, install = true }), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, on.StatusCode);
        Assert.Equal("tools,apps.install", await rig.Db.ScalarAsync<string>("select array_to_string(scopes, ',') from ai_apps where id = $1", id));
        await AppLinkTests.Fresh(rig, true);
        await rig.Http.SendAsync(Req(HttpMethod.Put, "/api/ai/apps/" + id, rig.Cookie, new { scopes = new[] { "tools", "notify" } }), TestContext.Current.CancellationToken);      // a save of the ticks keeps it
        Assert.Equal("notify,tools,apps.install", await rig.Db.ScalarAsync<string>("select array_to_string(scopes, ',') from ai_apps where id = $1", id));
        // an install grant never holds it, whatever is asked
        var code = await CodeAsync(rig, key, Wish("signin,tools,apps.install,statements"));
        var t = await Json(await Exchange(rig, code));
        Assert.Equal(["signin", "tools"], t.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray());
    }

    [Fact]
    public async Task The_scopes_are_cut_to_what_is_offered_and_a_wish_JulOS_cannot_fulfil_is_refused_before_any_code_exists()
    {
        await using var rig = await AppLinkTests.Start();
        var docker = await DockerKeyAsync(rig);
        // bindings has no way yet: cut; ai without the AI app linked: refused; notify without signin: refused; nothing known: refused
        var cut = await Json(await Exchange(rig, await CodeAsync(rig, docker, Wish("tools,bindings,signin"))));
        Assert.Equal(["signin", "tools"], cut.GetProperty("scopes").EnumerateArray().Select(e => e.GetString()).ToArray());
        var ai = await Issue(rig, docker, Wish("ai,signin", "https://b.example"));
        Assert.Equal(HttpStatusCode.Conflict, ai.StatusCode);
        var w = Wish("notify,tools", "https://c.example"); w.Remove("signin_redirect");
        Assert.Equal(HttpStatusCode.BadRequest, (await Issue(rig, docker, w)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Issue(rig, docker, Wish("bindings,nonsense", "https://d.example"))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Issue(rig, docker, Wish("tools", "https://e.example/with/path"))).StatusCode);       // an origin only
        Assert.Equal(HttpStatusCode.BadRequest, (await Issue(rig, docker, Wish("tools", "http://app.example"))).StatusCode);                // https only
        var foreign = Wish("signin", "https://f.example"); foreign["signin_redirect"] = "https://other.example/cb";
        Assert.Equal(HttpStatusCode.BadRequest, (await Issue(rig, docker, foreign)).StatusCode);                                            // one origin for every address
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from app_install_codes"));
    }

    [Fact]
    public async Task A_code_works_once_a_second_use_is_refused_and_with_the_right_origin_revokes_what_it_made()
    {
        await using var rig = await AppLinkTests.Start();
        var docker = await DockerKeyAsync(rig);
        var code = await CodeAsync(rig, docker);
        var t = await Json(await Exchange(rig, code));
        var key = t.GetProperty("key").GetString()!;
        var clientId = t.GetProperty("signin").GetProperty("clientId").GetString()!;
        Assert.Equal(HttpStatusCode.OK, await AppLinkTests.Probe(rig, key));

        // replay from somewhere else, wrong origin: a plain refusal, nothing revoked
        var other = await Exchange(rig, code, "https://evil.example");
        Assert.Equal(HttpStatusCode.BadRequest, other.StatusCode);
        Assert.Equal("invalid_grant", await ErrCode(other));
        Assert.Equal(HttpStatusCode.OK, await AppLinkTests.Probe(rig, key));

        // replay by the holder (right origin): refused and the key and client are revoked
        var again = await Exchange(rig, code);
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal("invalid_grant", await ErrCode(again));
        Assert.Equal(HttpStatusCode.Unauthorized, await AppLinkTests.Probe(rig, key));
        Assert.False(await rig.Db.ScalarAsync<bool>("select enabled from oidc_apps where client_id = $1", clientId));
    }

    [Fact]
    public async Task An_old_code_shown_again_after_a_reinstall_revokes_nothing_of_the_newer_connection()
    {
        await using var rig = await AppLinkTests.Start();
        var docker = await DockerKeyAsync(rig);
        var codeA = await CodeAsync(rig, docker);
        var key1 = (await Json(await Exchange(rig, codeA))).GetProperty("key").GetString()!;
        var w = Wish(); w["replace"] = true;
        var t2 = await Json(await Exchange(rig, await CodeAsync(rig, docker, w)));
        var key2 = t2.GetProperty("key").GetString()!;
        var clientId = t2.GetProperty("signin").GetProperty("clientId").GetString()!;
        Assert.Equal(HttpStatusCode.Unauthorized, await AppLinkTests.Probe(rig, key1));

        var again = await Exchange(rig, codeA);                                                   // the old code, right origin
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        Assert.Equal("invalid_grant", await ErrCode(again));
        Assert.Equal(HttpStatusCode.OK, await AppLinkTests.Probe(rig, key2));                     // the new connection lives on
        Assert.True(await rig.Db.ScalarAsync<bool>("select enabled from oidc_apps where client_id = $1", clientId));
    }

    [Fact]
    public async Task An_old_install_code_shown_again_after_the_owner_reconnected_revokes_nothing()
    {
        await using var rig = await AppLinkTests.Start();
        var docker = await DockerKeyAsync(rig);
        var code = await CodeAsync(rig, docker);
        await Exchange(rig, code);
        await LinkByOwnerAsync(rig);                                                              // same origin, same row, a newer connection
        var again = await Exchange(rig, code);
        Assert.Equal("invalid_grant", await ErrCode(again));
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from app_links where revoked_at is null"));
    }

    [Fact]
    public async Task A_code_expires_after_30_minutes()
    {
        var time = new ManualTime(DateTimeOffset.UtcNow);
        await using var rig = await AppLinkTests.Start(time);
        var docker = await DockerKeyAsync(rig);
        var late = await CodeAsync(rig, docker);
        time.Advance(TimeSpan.FromMinutes(31));
        var res = await Exchange(rig, late);
        Assert.Equal(HttpStatusCode.BadRequest, res.StatusCode);
        Assert.Equal("invalid_grant", await ErrCode(res));
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from app_links"));

        var inTime = await CodeAsync(rig, docker);
        time.Advance(TimeSpan.FromMinutes(29));
        Assert.Equal(HttpStatusCode.OK, (await Exchange(rig, inTime)).StatusCode);
    }

    [Fact]
    public async Task A_wrong_origin_burns_the_code_and_a_made_up_code_gets_nothing_and_both_count_against_the_address()
    {
        await using var rig = await AppLinkTests.Start();
        var docker = await DockerKeyAsync(rig);
        var code = await CodeAsync(rig, docker);
        Assert.Equal(HttpStatusCode.BadRequest, (await Exchange(rig, code, "https://evil.example")).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Exchange(rig, code)).StatusCode);          // burned: the right origin does not help any more
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from app_links"));
        Assert.Equal(HttpStatusCode.BadRequest, (await Exchange(rig, "jos_inst_" + new string('a', 43))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Exchange(rig, "not-an-install-code")).StatusCode);
        Assert.Equal("invalid_request", await ErrCode(await Exchange(rig, null)));                // a broken body is the app's fault, no count
        // the limit holds before anything is compared: after 20 wrong tries even a good code is refused
        var good = await CodeAsync(rig, docker, Wish("tools", "https://g.example", "G"));
        for (var i = 0; i < 20; i++) await Exchange(rig, "jos_inst_" + new string('b', 43), "https://g.example");
        var blocked = await Exchange(rig, good, "https://g.example");
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.StatusCode);
    }

    [Fact]
    public async Task A_new_code_for_an_origin_replaces_the_unused_older_one_and_a_linked_origin_needs_replace()
    {
        await using var rig = await AppLinkTests.Start();
        var docker = await DockerKeyAsync(rig);
        var first = await CodeAsync(rig, docker);
        var second = await CodeAsync(rig, docker);
        Assert.Equal(HttpStatusCode.BadRequest, (await Exchange(rig, first)).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await Exchange(rig, second)).StatusCode);

        var linked = await Issue(rig, docker);
        Assert.Equal(HttpStatusCode.Conflict, linked.StatusCode);
        Assert.Equal("already_linked", await ErrCode(linked));
        var w = Wish(); w["replace"] = true;
        var third = await Exchange(rig, await CodeAsync(rig, docker, w));
        Assert.Equal(HttpStatusCode.OK, third.StatusCode);
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from app_links"));
    }

    [Fact]
    public async Task A_reinstall_gives_a_fresh_key_and_the_old_one_stops_working()
    {
        await using var rig = await AppLinkTests.Start();
        var docker = await DockerKeyAsync(rig);
        var old = (await Json(await Exchange(rig, await CodeAsync(rig, docker)))).GetProperty("key").GetString()!;
        var w = Wish(); w["replace"] = true;
        var t = await Json(await Exchange(rig, await CodeAsync(rig, docker, w)));
        Assert.Equal(JsonValueKind.String, t.GetProperty("key").ValueKind);
        Assert.NotEqual(old, t.GetProperty("key").GetString());
        Assert.Equal(HttpStatusCode.Unauthorized, await AppLinkTests.Probe(rig, old));
    }

    private static async Task<Guid> IdOf(OidcRig rig, string key) => (await rig.Server.Services.GetRequiredService<AiAppStore>().FindByKeyAsync(key, TestContext.Current.CancellationToken))!.Id;

    private static async Task LinkByOwnerAsync(OidcRig rig)
    {
        var ask = AppLinkTests.NewAsk(name: "Todo", tweak: q => { q["return"] = Origin + "/connect/back"; q["signin_redirect"] = Origin + "/cb"; q["signin_post_logout"] = Origin + "/bye"; q.Remove("signin_backchannel_logout"); });
        await AppLinkTests.LinkAsync(rig, ask);
    }

    [Fact]
    public async Task The_AI_app_and_JulOS_itself_can_never_be_installed_over_not_even_with_replace_and_nothing_gets_statements()
    {
        await using var rig = await AppLinkTests.Start();
        var docker = await DockerKeyAsync(rig);
        var (aiId, _) = await AiLinkKit.SharedAiAppAsync(rig.Server.Services, await rig.Db.ScalarAsync<Guid>("select id from users limit 1"), TestContext.Current.CancellationToken);
        var w = Wish("signin,tools", AiLinkKit.AiOrigin, "KI"); w["replace"] = true;
        Assert.Equal(HttpStatusCode.BadRequest, (await Issue(rig, docker, w)).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await Issue(rig, docker, Wish("signin,tools", "http://localhost", "Self"))).StatusCode);
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from app_install_codes"));
        // a code stored for such an origin anyway (an older code, a changed setup) is refused at the exchange and nothing changes
        var grant = new InstallGrant("KI", AiLinkKit.AiOrigin, AiLinkKit.AiOrigin + "/connect/back", ["tools"], null, null, null, null, false, true);
        var code = AppInstallRules.NewCode();
        await rig.Db.ExecAsync("insert into app_install_codes (hash, origin, request, issued_by, created_at, expires_at) values ($1, $2, $3, $4, now(), now() + interval '10 minutes')",
            OidcRules.Hash(code), AiLinkKit.AiOrigin, JsonSerializer.Serialize(grant, new JsonSerializerOptions(JsonSerializerDefaults.Web)), await IdOf(rig, docker));
        Assert.Equal(HttpStatusCode.BadRequest, (await Exchange(rig, code, AiLinkKit.AiOrigin)).StatusCode);
        Assert.Equal("tools,statements", await rig.Db.ScalarAsync<string>("select array_to_string(scopes, ',') from ai_apps where id = $1", aiId));
    }

    [Fact]
    public async Task Replace_works_only_for_a_link_the_same_issuing_app_installed()
    {
        await using var rig = await AppLinkTests.Start();
        var docker = await DockerKeyAsync(rig);
        var apps = rig.Server.Services.GetRequiredService<AiAppStore>();
        var (other, otherKey) = await apps.CreateAsync("Other installer", [], TestContext.Current.CancellationToken);
        await apps.SetScopesAsync(other!.Id, ["apps.install"], TestContext.Current.CancellationToken);
        var w = Wish(); w["replace"] = true;

        // a link made through the owner's page is nobody's to replace
        await LinkByOwnerAsync(rig);
        var manual = await Issue(rig, docker, w);
        Assert.Equal(HttpStatusCode.Conflict, manual.StatusCode);
        Assert.Equal("already_linked", await ErrCode(manual));
        await rig.Db.ExecAsync("update app_links set revoked_at = now()");                      // unlinked: free again
        Assert.Equal(HttpStatusCode.OK, (await Exchange(rig, await CodeAsync(rig, docker))).StatusCode);

        // installed by one app: another installer may not replace it, the same one may
        var foreign = await Issue(rig, otherKey!, w);
        Assert.Equal(HttpStatusCode.Conflict, foreign.StatusCode);
        Assert.Equal("already_linked", await ErrCode(foreign));
        Assert.Equal(HttpStatusCode.OK, (await Exchange(rig, await CodeAsync(rig, docker, w))).StatusCode);
    }

    [Fact]
    public async Task A_link_that_appears_after_the_code_was_issued_is_refused_at_the_exchange_without_replace()
    {
        await using var rig = await AppLinkTests.Start();
        var docker = await DockerKeyAsync(rig);
        var code = await CodeAsync(rig, docker);
        await LinkByOwnerAsync(rig);
        var res = await Exchange(rig, code);
        Assert.Equal(HttpStatusCode.Conflict, res.StatusCode);
        Assert.Equal("already_linked", await ErrCode(res));
        // the owner's link is untouched: still one link, its key still there
        Assert.Equal(1L, await rig.Db.ScalarAsync<long>("select count(*) from app_links where revoked_at is null"));
    }

    [Fact]
    public async Task A_code_dies_with_its_issuer_when_blocked_or_without_the_scope_and_unused_codes_are_deleted()
    {
        await using var rig = await AppLinkTests.Start();
        var docker = await DockerKeyAsync(rig);
        var id = await IdOf(rig, docker);
        var apps = rig.Server.Services.GetRequiredService<AiAppStore>();

        var c1 = await CodeAsync(rig, docker);
        await apps.SetActiveAsync(id, false, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, (await Exchange(rig, c1)).StatusCode);           // blocked: refused at the exchange
        await apps.SetActiveAsync(id, true, TestContext.Current.CancellationToken);

        var c2 = await CodeAsync(rig, docker, Wish("tools", "https://i.example", "I"));
        await apps.SetScopesAsync(id, [], TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.BadRequest, (await Exchange(rig, c2, "https://i.example")).StatusCode);           // scope removed: refused
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from app_links"));

        // through the owner's calls the unused codes are deleted as well
        await apps.SetScopesAsync(id, ["apps.install"], TestContext.Current.CancellationToken);
        await CodeAsync(rig, docker, Wish("tools", "https://h.example", "H"));
        await AppLinkTests.Fresh(rig, true);
        var off = await rig.Http.SendAsync(Req(HttpMethod.Put, "/api/ai/apps/" + id, rig.Cookie, new { scopes = Array.Empty<string>(), install = false }), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, off.StatusCode);
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from app_install_codes where used_at is null and issued_by = $1", id));
    }

    [Fact]
    public async Task The_key_holder_cannot_set_the_private_network_or_a_back_channel_address_and_a_change_of_a_key_needs_the_second_factor_always()
    {
        await using var rig = await AppLinkTests.Start();
        var docker = await DockerKeyAsync(rig);
        var b = Wish(); b["signin_backchannel_logout"] = Origin + "/logout";
        Assert.Equal(HttpStatusCode.BadRequest, (await Issue(rig, docker, b)).StatusCode);
        var p = Wish(); p["private_network"] = true;
        Assert.Equal(HttpStatusCode.BadRequest, (await Issue(rig, docker, p)).StatusCode);
        Assert.Equal(0L, await rig.Db.ScalarAsync<long>("select count(*) from app_install_codes"));
        // no fresh second factor: the change of the scopes (the install field included) is refused
        await AppLinkTests.Fresh(rig, false);
        var res = await rig.Http.SendAsync(Req(HttpMethod.Put, "/api/ai/apps/" + await IdOf(rig, docker), rig.Cookie, new { scopes = Array.Empty<string>(), install = true }), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Forbidden, res.StatusCode);
    }
}
