using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using JulOS.Hub;
using JulOS.Tests.Import;
using Microsoft.IdentityModel.Tokens;

namespace JulOS.Tests.Hub;

/// <summary>
/// The administration of the sign-in centre (step 3c) through its real pages on the imported made-up old install: register an app and sign in to it with the new secret, block, new secret, roles, the rule of the owner, the rotation of the signing key, and that
/// nobody but the owner gets in. A step that asks "Really?" (AUTH-15, decision 762) gets its press from the test, as the button of the question would.
/// </summary>
public sealed partial class CentreTests
{
    private const string NewReturn = "https://newapp.example.com/callback";

    [GeneratedRegex("""<code class="secret copy-text">([^<]*)</code>""")]
    private static partial Regex Secrets();

    private sealed class Pages(IssuerHost host, string session)
    {
        public Task<HttpResponseMessage> GetAsync(string path) => host.Kit.Client.SendAsync(host.Kit.Get(path, session));

        /// <summary>A post as the page's form sends it; a step that asks "Really?" gets its press (AUTH-15, decision 762).</summary>
        public async Task<(HttpStatusCode Status, string Html, string? Location)> PostAsync(string path, params (string, string)[] fields)
        {
            var answer = await SendAsync(path, fields);
            if (!ReallyKit.IsReally(answer.Status, answer.Html)) return answer;
            var (action, question) = ReallyKit.Question(answer.Html);
            return await SendAsync(action, question);
        }

        private async Task<(HttpStatusCode Status, string Html, string? Location)> SendAsync(string path, (string, string)[] fields)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))) };
            request.Headers.Add("Cookie", Base.Service.Cookies.SessionName(new Base.Service.AppId(JulOSHost.AppIdValue), https: false) + "=" + session);
            request.Headers.Add("Origin", "http://localhost");
            request.Headers.Add("X-Base", "1");
            request.Headers.Add("Accept-Language", "en");
            using var response = await host.Client.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.Location?.OriginalString);
        }
    }

    private static async Task<Pages> OwnerAsync(IssuerHost host) => new(host, await host.SessionOfAsync(OldInstall.OwnerId));

    private static (string ClientId, string Secret) MadeApp(string html)
    {
        var found = Secrets().Matches(html).Select(m => System.Net.WebUtility.HtmlDecode(m.Groups[1].Value)).ToList();
        Assert.Equal(2, found.Count);          // the client id and the secret, nothing else
        return (found[0], found[1]);
    }

    private static (string, string)[] AppForm(string name = "Newapp", string redirects = NewReturn, string roles = "admin, member") =>
        [("name", name), ("redirect_uris", redirects), ("post_logout_uris", ""), ("backchannel_uri", ""), ("roles", roles)];

    private static async Task<Guid> AppIdAsync(IssuerHost host, string clientId) => await host.Data.ScalarAsync<Guid>("select id from oidc_apps where client_id = $1", CancellationToken.None, clientId);

    /// <summary>The whole way of a person to the tokens of an app registered in the test: authorize with the session, then the exchange with the secret.</summary>
    private static async Task<(HttpStatusCode Status, string Body)> SignInAsync(IssuerHost host, string session, string clientId, string secret)
    {
        using var visit = await host.GetAsync(host.AuthorizeUrl(clientId: clientId, redirect: NewReturn), session);
        var to = IssuerHost.Target(await visit.Content.ReadAsStringAsync());
        if (!to.StartsWith(NewReturn + "?code=", StringComparison.Ordinal)) return (HttpStatusCode.Forbidden, to);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/oidc/token") { Content = new FormUrlEncodedContent(
            [new("grant_type", "authorization_code"), new("redirect_uri", NewReturn), new("code", IssuerHost.Query(to)["code"]), new("code_verifier", IssuerHost.Verifier), new("client_id", clientId), new("client_secret", secret)]) };
        using var answer = await host.Client.SendAsync(request);
        return (answer.StatusCode, await answer.Content.ReadAsStringAsync());
    }

    private static string IdToken(string body) { using var d = System.Text.Json.JsonDocument.Parse(body); return d.RootElement.GetProperty("id_token").GetString()!; }

    [Fact]
    public async Task An_app_registered_at_the_pages_signs_a_person_in_with_the_secret_that_was_shown_once()
    {
        await using var host = await IssuerHost.StartAsync();
        var owner = await OwnerAsync(host);

        var made = await owner.PostAsync("/centre/apps/new", AppForm());
        Assert.Equal(HttpStatusCode.OK, made.Status);
        Assert.Contains("only this once", made.Html);
        var (clientId, secret) = MadeApp(made.Html);
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_apps where name = 'Newapp'"));
        Assert.Equal(IssuerRules.Hash(secret), await host.Data.ScalarAsync<string>("select secret_hash from oidc_apps where client_id = $1", CancellationToken.None, clientId));          // only the hash is kept
        Assert.Equal(1, await host.CountAsync("select count(*) from account_audit where event = 'oidc.app.create' and detail = 'Newapp'"));

        // a visit shows the app but never the secret again
        using var page = await owner.GetAsync("/centre/apps/" + await AppIdAsync(host, clientId));
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        Assert.DoesNotContain(secret, await page.Content.ReadAsStringAsync());

        // the owner is admin in the new app without a row; the member has no role there yet, so nothing is issued
        var (status, body) = await SignInAsync(host, await host.SessionOfAsync(OldInstall.OwnerId), clientId, secret);
        Assert.Equal(HttpStatusCode.OK, status);
        Assert.Equal("admin", (await host.VerifyAsync(IdToken(body), audience: clientId)).GetClaim("role").Value);
    }

    [Fact]
    public async Task Every_step_of_the_administration_asks_Really_first_and_changes_nothing_without_the_press()
    {
        await using var host = await IssuerHost.StartAsync();
        var session = await host.SessionOfAsync(OldInstall.OwnerId);
        var app = OldInstall.AppId;
        var before = await host.CountAsync("select (select count(*) from oidc_apps) + (select count(*) from oidc_roles) + (select count(*) from oidc_keys) + (select count(*) from instance_settings)");
        foreach (var (path, fields) in new (string, (string, string)[])[]
        {
            ("/centre/apps/new", AppForm()), ($"/centre/apps/{app}/edit", AppForm(roles: "admin, user")), ($"/centre/apps/{app}/secret", []), ($"/centre/apps/{app}/block", []), ($"/centre/apps/{app}/delete", []),
            ($"/centre/apps/{app}/roles/{OldInstall.MemberId}", [("role", "user")]), ("/centre/keys/rotate", []), ("/centre/address", [("issuer", "")]), ("/centre/owner", [("person", OldInstall.MemberId.ToString())]),
        })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))) };
            request.Headers.Add("Cookie", Base.Service.Cookies.SessionName(new Base.Service.AppId(JulOSHost.AppIdValue), https: false) + "=" + session);
            request.Headers.Add("Origin", "http://localhost");
            request.Headers.Add("X-Base", "1");
            using var response = await host.Client.SendAsync(request);
            Assert.True(ReallyKit.IsReally(response.StatusCode, await response.Content.ReadAsStringAsync()), $"{path}: {(int)response.StatusCode} {response.Headers.Location}");
        }
        Assert.Equal(before, await host.CountAsync("select (select count(*) from oidc_apps) + (select count(*) from oidc_roles) + (select count(*) from oidc_keys) + (select count(*) from instance_settings)"));
    }

    [Fact]
    public async Task A_wrong_form_names_every_wrong_field_at_once_and_writes_nothing()
    {
        await using var host = await IssuerHost.StartAsync();
        var owner = await OwnerAsync(host);
        var before = await host.CountAsync("select count(*) from oidc_apps");
        var bad = await owner.PostAsync("/centre/apps/new", AppForm(name: "", redirects: "http://insecure.example.com/cb", roles: "Admin Role"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.Status);
        Assert.Contains("Please fill this in", bad.Html);
        Assert.Contains("This is not a valid address", bad.Html);
        Assert.Contains("1 to 12 roles", bad.Html);
        Assert.Equal(before, await host.CountAsync("select count(*) from oidc_apps"));
        // the name of an app is unique
        var taken = await owner.PostAsync("/centre/apps/new", AppForm(name: (await host.Data.ScalarAsync<string>("select upper(name) from oidc_apps where id = $1", CancellationToken.None, OldInstall.AppId))!));
        Assert.Equal(before, await host.CountAsync("select count(*) from oidc_apps"));
        Assert.Contains("registered already", taken.Html);
    }

    [Fact]
    public async Task A_blocked_app_gets_no_code_and_its_sessions_end_and_unblocking_lets_it_in_again()
    {
        await using var host = await IssuerHost.StartAsync();
        var owner = await OwnerAsync(host);
        var member = await host.SessionOfAsync(OldInstall.MemberId);
        await host.SignInAsync(member);                                      // a grant exists
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_grants where app_id = $1", OldInstall.AppId));

        var blocked = await owner.PostAsync($"/centre/apps/{OldInstall.AppId}/block");
        Assert.Equal(HttpStatusCode.SeeOther, blocked.Status);
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_grants where app_id = $1", OldInstall.AppId));
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_logouts where app_id = $1 and reason = 'app_disabled'", OldInstall.AppId));
        var to = await host.VisitAsync(host.AuthorizeUrl(), member);
        Assert.DoesNotContain("code=", to);

        await owner.PostAsync($"/centre/apps/{OldInstall.AppId}/unblock");
        Assert.StartsWith(OldInstall.AppReturn + "?code=", await host.VisitAsync(host.AuthorizeUrl(), member));
        Assert.Equal(1, await host.CountAsync("select count(*) from account_audit where event = 'oidc.app.disable'"));
        Assert.Equal(1, await host.CountAsync("select count(*) from account_audit where event = 'oidc.app.enable'"));
    }

    [Fact]
    public async Task A_new_secret_stops_the_old_one_and_the_new_one_works_and_is_shown_once()
    {
        await using var host = await IssuerHost.StartAsync();
        var owner = await OwnerAsync(host);
        var made = await owner.PostAsync($"/centre/apps/{OldInstall.AppId}/secret");
        Assert.Equal(HttpStatusCode.OK, made.Status);
        var (_, secret) = MadeApp(made.Html);
        Assert.NotEqual(OldInstall.AppSecret, secret);

        var session = await host.SessionOfAsync(OldInstall.MemberId);
        using var old = await host.TokenAsync(await host.CodeAsync(session), secret: OldInstall.AppSecret);
        Assert.Equal(HttpStatusCode.Unauthorized, old.StatusCode);
        using var fresh = await host.TokenAsync(await host.CodeAsync(session), secret: secret);
        Assert.Equal(HttpStatusCode.OK, fresh.StatusCode);
        Assert.Equal(1, await host.CountAsync("select count(*) from account_audit where event = 'oidc.app.secret'"));
    }

    [Fact]
    public async Task The_role_of_a_person_in_an_app_is_given_changed_and_taken_and_the_next_id_token_says_so()
    {
        await using var host = await IssuerHost.StartAsync();
        var owner = await OwnerAsync(host);
        var member = await host.SessionOfAsync(OldInstall.MemberId);
        var before = await host.VerifyAsync((await host.SignInAsync(member)).IdToken);
        Assert.Equal("editor", before.GetClaim("role").Value);

        // the role changes: the session in the app ends (a logout token is queued) and the next id_token carries the new role
        var changed = await owner.PostAsync($"/centre/apps/{OldInstall.AppId}/roles/{OldInstall.MemberId}", ("role", "user"));
        Assert.Equal(HttpStatusCode.SeeOther, changed.Status);
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_logouts where app_id = $1 and reason = 'role_changed'", OldInstall.AppId));
        Assert.Equal("user", (await host.VerifyAsync((await host.SignInAsync(member)).IdToken)).GetClaim("role").Value);

        // a role the app does not offer is refused at the field
        var unknown = await owner.PostAsync($"/centre/apps/{OldInstall.AppId}/roles/{OldInstall.MemberId}", ("role", "emperor"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, unknown.Status);
        Assert.Contains("does not offer this role", unknown.Html);

        // taken away: no access
        await owner.PostAsync($"/centre/apps/{OldInstall.AppId}/roles/{OldInstall.MemberId}", ("role", ""));
        Assert.StartsWith("/oidc/no-access", await host.VisitAsync(host.AuthorizeUrl(), member));
        Assert.Equal(1, await host.CountAsync("select count(*) from account_audit where event = 'oidc.role.remove'"));
    }

    [Fact]
    public async Task A_second_administrator_of_JulOS_is_not_admin_in_the_apps_but_the_owner_is()
    {
        await using var host = await IssuerHost.StartAsync();
        var second = await host.Kit.AddPersonAsync("second-admin", "admin");
        var secondSession = second.Token;
        // the owner is the pinned person, carried by the import; the second administrator is a person like any other here: no role, no code
        Assert.Equal(OldInstall.OwnerId.ToString(), await host.Data.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'oidc.owner'", CancellationToken.None));
        Assert.StartsWith("/oidc/no-access", await host.VisitAsync(host.AuthorizeUrl(), secondSession));
        Assert.Equal("admin", (await host.VerifyAsync((await host.SignInAsync(await host.SessionOfAsync(OldInstall.OwnerId))).IdToken)).GetClaim("role").Value);

        // only the owner gives them a role, and then they have exactly that
        var owner = await OwnerAsync(host);
        await owner.PostAsync($"/centre/apps/{OldInstall.AppId}/roles/{second.Id}", ("role", "user"));
        Assert.Equal("user", (await host.VerifyAsync((await host.SignInAsync(secondSession)).IdToken)).GetClaim("role").Value);

        // the owner is given nothing
        var refused = await owner.PostAsync($"/centre/apps/{OldInstall.AppId}/roles/{OldInstall.OwnerId}", ("role", "user"));
        Assert.Equal(HttpStatusCode.NotFound, refused.Status);
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_roles where user_id = $1", OldInstall.OwnerId));
    }

    [Fact]
    public async Task Handing_the_centre_over_changes_who_is_admin_everywhere_and_ends_the_sessions_of_both()
    {
        await using var host = await IssuerHost.StartAsync();
        var second = await host.Kit.AddPersonAsync("second-admin", "admin");
        var owner = await OwnerAsync(host);
        await host.SignInAsync(await host.SessionOfAsync(OldInstall.OwnerId));
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_grants where user_id = $1", OldInstall.OwnerId));

        var done = await owner.PostAsync("/centre/owner", ("person", second.Id.ToString()));
        Assert.Equal(HttpStatusCode.SeeOther, done.Status);
        Assert.Equal(second.Id.ToString(), await host.Data.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'oidc.owner'", CancellationToken.None));
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_grants where user_id = $1", OldInstall.OwnerId));
        Assert.Equal("admin", (await host.VerifyAsync((await host.SignInAsync(second.Token)).IdToken)).GetClaim("role").Value);
        Assert.StartsWith("/oidc/no-access", await host.VisitAsync(host.AuthorizeUrl(), await host.SessionOfAsync(OldInstall.OwnerId)));          // the old owner is a person like any other now
        using var oldOwnerPage = await host.Kit.Client.SendAsync(host.Kit.Get("/centre", await host.SessionOfAsync(OldInstall.OwnerId)));
        Assert.Equal(HttpStatusCode.Forbidden, oldOwnerPage.StatusCode);

        // somebody who is no administrator cannot be the owner
        var newOwner = new Pages(host, second.Token);
        var member = await newOwner.PostAsync("/centre/owner", ("person", OldInstall.MemberId.ToString()));
        Assert.Equal(second.Id.ToString(), await host.Data.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'oidc.owner'", CancellationToken.None));
        Assert.Contains("active administrator", member.Html);
    }

    [Fact]
    public async Task Rotating_the_signing_key_keeps_the_tokens_of_the_old_key_verifiable_during_the_overlap_only()
    {
        await using var host = await IssuerHost.StartAsync();
        var owner = await OwnerAsync(host);
        var oldToken = (await host.SignInAsync(await host.SessionOfAsync(OldInstall.MemberId))).IdToken;
        var oldKid = new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(oldToken).Kid;

        var done = await owner.PostAsync("/centre/keys/rotate");
        Assert.Equal(HttpStatusCode.SeeOther, done.Status);
        Assert.Equal(1, await host.CountAsync("select count(*) from account_audit where event = 'oidc.key.rotate'"));
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_keys where retired_at is null"));

        // the old token still checks against what is published now; a new one is signed with another key
        await host.VerifyAsync(oldToken, lifetime: false);
        var newToken = (await host.SignInAsync(await host.SessionOfAsync(OldInstall.MemberId))).IdToken;
        Assert.NotEqual(oldKid, new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(newToken).Kid);
        await host.VerifyAsync(newToken);
        var kids = (await host.JwksAsync()).Keys.Select(k => k.Kid).ToList();
        Assert.Contains(oldKid, kids);

        // after the overlap the old key leaves the list: its tokens are not accepted any more
        host.Clock.Advance(IssuerKeys.Grace + TimeSpan.FromMinutes(1));
        await Task.Delay(100);
        var later = (await host.JwksAsync()).Keys.Select(k => k.Kid).ToList();
        Assert.DoesNotContain(oldKid, later);
        Assert.Single(later, k => k == new Microsoft.IdentityModel.JsonWebTokens.JsonWebToken(newToken).Kid);
    }

    [Fact]
    public async Task Changing_an_app_drops_the_roles_it_no_longer_offers_and_removing_it_takes_everything_with_it()
    {
        await using var host = await IssuerHost.StartAsync();
        var owner = await OwnerAsync(host);
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_roles where app_id = $1 and role = 'editor'", OldInstall.AppId));
        var edit = await owner.PostAsync($"/centre/apps/{OldInstall.AppId}/edit", AppForm(name: "Renamed", redirects: OldInstall.AppReturn, roles: "admin, user"));
        Assert.Equal(HttpStatusCode.SeeOther, edit.Status);
        Assert.Equal("Renamed", await host.Data.ScalarAsync<string>("select name from oidc_apps where id = $1", CancellationToken.None, OldInstall.AppId));
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_roles where app_id = $1 and role = 'editor'", OldInstall.AppId));          // 'editor' is no role of the app any more

        var removed = await owner.PostAsync($"/centre/apps/{OldInstall.AppId}/delete");
        Assert.Equal(HttpStatusCode.SeeOther, removed.Status);
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_apps where id = $1", OldInstall.AppId));
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_roles where app_id = $1", OldInstall.AppId));
        using var gone = await owner.GetAsync($"/centre/apps/{OldInstall.AppId}");
        Assert.Equal(HttpStatusCode.NotFound, gone.StatusCode);
    }

    [Fact]
    public async Task The_address_of_the_centre_is_set_checked_and_cleared_by_the_owner()
    {
        await using var host = await IssuerHost.StartAsync();
        var owner = await OwnerAsync(host);
        var bad = await owner.PostAsync("/centre/address", ("issuer", "http://insecure.example.com"));
        Assert.Contains("not a valid address", bad.Html);
        Assert.Equal(OldInstall.IssuerAddress, await host.Data.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'oidc.issuer'", CancellationToken.None));

        await owner.PostAsync("/centre/address", ("issuer", "https://julos2.example.com/"));
        Assert.Equal("https://julos2.example.com", await host.Data.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'oidc.issuer'", CancellationToken.None));
        await owner.PostAsync("/centre/address", ("issuer", ""));
        Assert.Equal(0, await host.CountAsync("select count(*) from instance_settings where key = 'oidc.issuer'"));
        using var discovery = await host.Client.GetAsync("/.well-known/openid-configuration");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, discovery.StatusCode);
    }

    [Fact]
    public async Task Nobody_but_the_owner_gets_into_any_page_of_the_centre_and_a_post_changes_nothing()
    {
        await using var host = await IssuerHost.StartAsync();
        var second = await host.Kit.AddPersonAsync("second-admin", "admin");
        var member = await host.Kit.AddPersonAsync("plain-member", "member");
        var app = OldInstall.AppId;
        string[] paths =
        [
            "/centre", "/centre/apps/new", $"/centre/apps/{app}", $"/centre/apps/{app}/edit", $"/centre/apps/{app}/secret", $"/centre/apps/{app}/block", $"/centre/apps/{app}/unblock",
            $"/centre/apps/{app}/delete", $"/centre/apps/{app}/roles/{OldInstall.MemberId}", "/centre/address", "/centre/owner", "/centre/keys/rotate",
        ];
        var owner = await OwnerAsync(host);
        foreach (var path in paths)
        {
            using var ok = await owner.GetAsync(path);
            Assert.True(ok.StatusCode == HttpStatusCode.OK, $"{path}: the owner got {(int)ok.StatusCode}");
            foreach (var (who, token) in new[] { ("a second administrator", second.Token), ("a member", member.Token) })
            {
                using var refused = await host.Kit.Client.SendAsync(host.Kit.Get(path, token));
                Assert.True(refused.StatusCode == HttpStatusCode.Forbidden, $"{path}: {who} got {(int)refused.StatusCode}");
            }
        }

        // the same for what a post would do, with the press in hand: nothing happens
        var before = await host.CountAsync("select (select count(*) from oidc_apps) + (select count(*) from oidc_roles) + (select count(*) from oidc_keys) + (select count(*) from account_audit where event like 'oidc.%')");
        foreach (var (token, id) in new[] { (second.Token, second.Id), (member.Token, member.Id) })
        {
            var intruder = new Pages(host, token);
            await intruder.PostAsync("/centre/apps/new", AppForm());
            await intruder.PostAsync($"/centre/apps/{app}/delete");
            await intruder.PostAsync($"/centre/apps/{app}/block");
            await intruder.PostAsync($"/centre/apps/{app}/roles/{id}", ("role", "admin"));
            await intruder.PostAsync("/centre/keys/rotate");
            await intruder.PostAsync("/centre/owner", ("person", id.ToString()));
            await intruder.PostAsync("/centre/address", ("issuer", ""));
        }
        Assert.Equal(before, await host.CountAsync("select (select count(*) from oidc_apps) + (select count(*) from oidc_roles) + (select count(*) from oidc_keys) + (select count(*) from account_audit where event like 'oidc.%')"));
        Assert.Equal(OldInstall.OwnerId.ToString(), await host.Data.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'oidc.owner'", CancellationToken.None));
    }
}
