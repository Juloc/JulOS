using System.Net;
using System.Text.Json;
using Base.Data;
using Base.Web;
using JulOS.Tests.Hub;
using JulOS.Tests.Import;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Links;

/// <summary>
/// The install code (docs/ON-BASE.md step 4, S3): the owner mints it after "Really?"; it works once, for one origin, for thirty minutes; a replay takes back only what its own exchange made; a live link is replaced only by the store that made it; JulOS's own address and the AI
/// app's are never given away. Every origin, code and key here is made up (SEC-06).
/// </summary>
public class InstallCodeTests
{
    private static string Str(JsonElement e, params string[] path) { foreach (var p in path) e = e.GetProperty(p); return e.GetString()!; }

    [Fact]
    public async Task Only_codes_that_are_still_open_count_against_the_limit()
    {
        await using var h = await LinksHost.StartAsync();
        var now = h.Centre.Clock.GetUtcNow();
        // twenty codes that were never used and ran out ten minutes ago (still within the time they are kept)
        for (var i = 0; i < JulOS.Links.LinkRules.MaxOpenCodes; i++)
            await h.Centre.Data.ExecAsync("insert into app_install_codes (hash, origin, scopes, replace, created_at, expires_at) values ($1, $2, $3, false, $4, $5)", CancellationToken.None,
                "expired-" + i, $"https://expired{i}.example.com", new[] { "signin" }, now - TimeSpan.FromMinutes(40), now - TimeSpan.FromMinutes(10));
        await h.NewCodeAsync();          // a code can be made (the helper checks the answer is 200): none of the twenty is open any more

        // twenty codes that are open do fill it
        await h.Centre.Data.ExecAsync("update app_install_codes set expires_at = $1 where hash like 'expired-%'", CancellationToken.None, now + TimeSpan.FromMinutes(10));
        var refused = await h.IssueAsync(LinksHost.CodeForm());          // a form that is right in itself: only the limit refuses it
        Assert.Contains("let some run out", refused.Html);
    }

    [Fact]
    public async Task The_form_offers_all_seven_rights_and_a_code_carries_the_three_that_were_missing()
    {
        await using var h = await LinksHost.StartAsync();
        var page = await h.GetAsync("/centre/install", h.Owner);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        // every right has its tick but the plain right report: every code carries it, so nobody has to set it (decision 133)
        foreach (var s in JulOS.Links.LinkRules.Offered.Where(s => s != JulOS.Links.LinkRules.Report)) Assert.Contains($"name=\"scope_{s}\"", page.Html);
        Assert.DoesNotContain("name=\"scope_report\"", page.Html);

        await h.NewCodeAsync(LinksHost.CodeForm(scopes: "signin,vault,hosts,agent"));
        var scopes = await h.ScalarAsync<string[]>("select scopes from app_install_codes");
        Assert.Contains("vault", scopes);
        Assert.Contains("hosts", scopes);
        Assert.Contains("agent", scopes);
        Assert.Contains("report", scopes);
    }

    [Fact]
    public async Task A_form_with_no_right_ticked_still_says_no_rights_and_makes_no_code_although_every_code_carries_report()
    {
        await using var h = await LinksHost.StartAsync();
        var answer = await h.IssueAsync(LinksHost.CodeForm(scopes: ""));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, answer.Status);
        Assert.DoesNotContain("jos_inst_", answer.Html);
        Assert.Equal(0, await h.CountAsync("select count(*) from app_install_codes"));
    }

    [Fact]
    public async Task A_code_links_the_app_once_and_gives_its_client_and_its_key()
    {
        await using var h = await LinksHost.StartAsync();
        var code = await h.NewCodeAsync();
        Assert.Equal(43, code.Length - LinkRulesPrefix);       // 256 bits in base64url, no more and no less

        var (status, body) = await h.InstallAsync(code);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.StartsWith("cak_", Str(body, "key"));
        Assert.Equal(OldInstall.IssuerAddress, Str(body, "signin", "issuer"));
        Assert.Equal(1, await h.CountAsync("select count(*) from app_links where origin = $1 and installed_by is null and generation = 1", LinksHost.TodoOrigin));
        Assert.Equal("todo", await h.ScalarAsync<string>("select client_id from connected_apps where origin = $1", LinksHost.TodoOrigin));

        // the second use is refused, and the code is no longer anything: only its hash was ever stored
        Assert.Equal(HttpStatusCode.BadRequest, (await h.InstallAsync(code)).Status);
        Assert.Equal(0, await h.CountAsync("select count(*) from app_install_codes where hash = $1", code));
    }

    private static int LinkRulesPrefix => JulOS.Links.LinkRules.CodePrefix.Length + 0;

    [Fact]
    public async Task A_wrong_origin_burns_the_code()
    {
        await using var h = await LinksHost.StartAsync();
        var code = await h.NewCodeAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await h.InstallAsync(code, "https://other.example.com")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.InstallAsync(code)).Status);
        Assert.Equal(0, await h.CountAsync("select count(*) from app_links"));
    }

    [Fact]
    public async Task A_code_that_is_thirty_minutes_old_does_not_work_and_a_made_up_one_does_not_either()
    {
        await using var h = await LinksHost.StartAsync();
        var code = await h.NewCodeAsync();
        h.Centre.Clock.Advance(TimeSpan.FromMinutes(31));
        Assert.Equal(HttpStatusCode.BadRequest, (await h.InstallAsync(code)).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.InstallAsync("jos_inst_" + new string('A', 43))).Status);
        Assert.Equal(0, await h.CountAsync("select count(*) from app_links"));
    }

    [Fact]
    public async Task A_newer_code_for_an_origin_takes_the_place_of_an_older_unused_one()
    {
        await using var h = await LinksHost.StartAsync();
        var older = await h.NewCodeAsync();
        var newer = await h.NewCodeAsync();
        Assert.Equal(HttpStatusCode.BadRequest, (await h.InstallAsync(older)).Status);
        Assert.Equal(HttpStatusCode.OK, (await h.InstallAsync(newer)).Status);
    }

    [Fact]
    public async Task A_replayed_code_takes_back_the_link_it_made()
    {
        await using var h = await LinksHost.StartAsync();
        var code = await h.NewCodeAsync();
        var (_, body) = await h.InstallAsync(code);
        var key = Str(body, "key");
        Assert.Equal(HttpStatusCode.BadRequest, (await h.InstallAsync(code)).Status);        // somebody who saw the code tries it again, from the app's own origin
        Assert.Equal(1, await h.CountAsync("select count(*) from connected_apps where origin = $1 and key_hash is null and revoked_at is not null", LinksHost.TodoOrigin));
        Assert.False(await h.ScalarAsync<bool>("select enabled from oidc_apps where name = 'Todo'"));
        Assert.Equal(HttpStatusCode.Unauthorized, await h.UnlinkAsync(key));
    }

    [Fact]
    public async Task A_replay_takes_back_nothing_of_a_newer_link()
    {
        await using var h = await LinksHost.StartAsync();
        var code = await h.NewCodeAsync();
        await h.InstallAsync(code);
        // the owner then connects the app on the consent page: a new generation of the same link
        var second = await h.ConnectAsync("signin,tools", replace: true);
        Assert.Equal(2L, await h.ScalarAsync<long>("select generation from app_links"));
        Assert.Equal(HttpStatusCode.BadRequest, (await h.InstallAsync(code)).Status);
        Assert.Equal(1, await h.CountAsync("select count(*) from connected_apps where origin = $1 and key_hash is not null and revoked_at is null", LinksHost.TodoOrigin));
        Assert.True(await h.ScalarAsync<bool>("select enabled from oidc_apps where name = 'Todo'"));
        Assert.StartsWith("cak_", Str(second, "key"));
    }

    [Fact]
    public async Task The_owners_own_code_never_replaces_a_live_link()
    {
        await using var h = await LinksHost.StartAsync();
        var code = await h.NewCodeAsync();
        // a live link: the page does not even make a code for the origin; and the code from before is refused at the exchange
        await h.ConnectAsync("signin,tools");
        var again = await h.IssueAsync(LinksHost.CodeForm());
        Assert.DoesNotContain("jos_inst_", again.Html);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.InstallAsync(code)).Status);
        Assert.Equal(1L, await h.ScalarAsync<long>("select generation from app_links"));
    }

    [Fact]
    public async Task Only_the_store_that_made_a_link_may_replace_it_and_only_with_a_code_that_says_so()
    {
        await using var h = await LinksHost.StartAsync();
        var store = await h.StoreAppAsync();
        var other = await h.StoreAppAsync("https://store2.example.com");

        Assert.Equal(HttpStatusCode.OK, (await h.InstallAsync(await h.StoreCodeAsync(store, replace: false))).Status);        // nothing there yet: fine
        Assert.Equal(store, await h.ScalarAsync<Guid>("select installed_by from app_links where origin = $1", LinksHost.TodoOrigin));

        Assert.Equal(HttpStatusCode.BadRequest, (await h.InstallAsync(await h.StoreCodeAsync(store, replace: false))).Status);          // the same store, but without "replace"
        Assert.Equal(HttpStatusCode.BadRequest, (await h.InstallAsync(await h.StoreCodeAsync(other, replace: true))).Status);           // another store
        Assert.Equal(1L, await h.ScalarAsync<long>("select generation from app_links"));

        var (status, body) = await h.InstallAsync(await h.StoreCodeAsync(store, replace: true));
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.StartsWith("cak_", Str(body, "key"));
        Assert.Equal(2L, await h.ScalarAsync<long>("select generation from app_links"));
    }

    [Fact]
    public async Task The_code_of_a_store_that_was_unlinked_is_no_code_any_more()
    {
        await using var h = await LinksHost.StartAsync();
        var store = await h.StoreAppAsync();
        var code = await h.StoreCodeAsync(store, replace: false);
        await h.Centre.Data.ExecAsync("update connected_apps set key_hash = null, revoked_at = now() where id = $1", CancellationToken.None, store);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.InstallAsync(code)).Status);
        Assert.Equal(0, await h.CountAsync("select count(*) from app_links"));
    }

    [Fact]
    public async Task JulOS_itself_and_the_ai_app_can_not_be_installed_not_at_the_page_and_not_at_the_exchange()
    {
        await using var h = await LinksHost.StartAsync();
        await h.Centre.Data.ExecAsync("insert into instance_settings (key, value) values ('tools.ai_origin', to_jsonb($1::text))", CancellationToken.None, FakeAi.Address);
        var store = await h.StoreAppAsync();
        foreach (var own in new[] { OldInstall.IssuerAddress, FakeAi.Address })
        {
            var page = await h.IssueAsync(LinksHost.CodeForm(origin: own, scopes: "tools"));
            Assert.DoesNotContain("jos_inst_", page.Html);
            Assert.Equal(0, await h.CountAsync("select count(*) from app_install_codes where created_by is not null"));
            // a code that was made before the setting was there (the world changed within the thirty minutes) is refused when it is used
            var code = await h.StoreCodeAsync(store, replace: false, origin: own, scopes: "tools");
            Assert.Equal(HttpStatusCode.BadRequest, (await h.InstallAsync(code, own)).Status);
            Assert.Equal(1, await h.CountAsync("select count(*) from app_install_codes where hash = $1 and used_at is not null", JulOS.Links.LinkRules.Hash(code)));          // the hook looked at it and burned it: it was not refused for another reason
        }
        Assert.Equal(0, await h.CountAsync("select count(*) from app_links"));
    }

    [Fact]
    public async Task Only_the_owner_mints_a_code_and_a_wrong_form_names_its_fields()
    {
        await using var h = await LinksHost.StartAsync();
        var asMember = await h.PostAsync("/centre/install", h.Member, OldInstall.MemberId, LinksHost.CodeForm());
        Assert.DoesNotContain("jos_inst_", asMember.Html);
        Assert.Equal(0, await h.CountAsync("select count(*) from app_install_codes"));

        var without = await h.PostAsync("/centre/install", h.Owner, null, LinksHost.CodeForm());          // no press of the owner: "Really?" on the same page
        Assert.True(ReallyKit.IsReally(without.Status, without.Html));
        Assert.DoesNotContain("jos_inst_", without.Html);
        Assert.Equal(0, await h.CountAsync("select count(*) from app_install_codes"));

        var wrong = await h.IssueAsync(LinksHost.CodeForm(origin: "http://todo.example.com/path", appId: "bad id"));
        Assert.DoesNotContain("jos_inst_", wrong.Html);
        Assert.Contains("origin", wrong.Html);
    }

    [Fact]
    public async Task The_install_makes_no_line_with_a_code_or_a_key_in_the_history()
    {
        await using var h = await LinksHost.StartAsync();
        var code = await h.NewCodeAsync();
        var (_, body) = await h.InstallAsync(code);
        var all = string.Join('\n', await h.Centre.Data.QueryAsync("select coalesce(detail, '') from account_audit", r => r.GetString(0), CancellationToken.None));
        Assert.DoesNotContain(code, all);
        Assert.DoesNotContain(Str(body, "key"), all);
    }

    [Fact]
    public async Task An_app_with_an_install_file_links_itself_at_its_first_start_and_its_people_sign_in_through_the_centre()
    {
        await using var h = await LinksHost.StartAsync();
        var code = await h.NewCodeAsync();
        var dir = Path.Combine(Path.GetTempPath(), "julos-install-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            await File.WriteAllTextAsync(Path.Combine(dir, "install.json"), JsonSerializer.Serialize(new Dictionary<string, string> { ["hub"] = OldInstall.IssuerAddress, ["origin"] = LinksHost.TodoOrigin, ["code"] = code }));
            var toCentre = new HttpMessageInvoker(h.Centre.Kit.App.GetTestServer().CreateHandler());
            await using var app = await AppKit.StartAsync(background: false, baseAddress: LinksHost.TodoOrigin, configure: b => b.Configuration["BASE_DATA"] = dir,
                afterBase: s => s.AddSingleton(new ConnectClient(new Forward(toCentre))));
            Assert.False(File.Exists(Path.Combine(dir, "install.json")));          // read once and deleted at once
            Assert.Equal(1, await h.CountAsync("select count(*) from app_links where origin = $1", LinksHost.TodoOrigin));
            Assert.Equal(1, await app.Data.ScalarAsync<long>("select count(*) from app_connections", CancellationToken.None));
        }
        finally { Directory.Delete(dir, true); }
    }

    private sealed class Forward(HttpMessageInvoker inner) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => inner.SendAsync(request, ct);
    }
}
