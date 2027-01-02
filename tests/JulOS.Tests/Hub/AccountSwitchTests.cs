using System.Net;
using Base.Accounts;
using Base.Data;
using Base.Service;
using JulOS.Desktop;
using JulOS.Hub;
using JulOS.Tests.Import;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Hub;

/// <summary>
/// Several accounts on one browser (base decision 1156, docs/SIGN-IN.md): the account that leaves loses its sessions at the apps before the next one gets there, and an app that did not take that stays closed.
/// </summary>
public class AccountSwitchTests
{
    private const string Mark = "AAAAAAAAAAAAAAAAAAAAAA";

    private static readonly AppId App = new(JulOSHost.AppIdValue);
    private static string Sid => Cookies.SessionName(App, false);
    private static string KeptName => Cookies.KeptName(App, false);

    /// <summary>The browser of the desk: its cookies, the pages' posts and the visit an app sends it on.</summary>
    private sealed class Browser(IssuerHost host)
    {
        public Dictionary<string, string> Jar { get; } = new() { [DeviceMark.CookieName(App, false)] = Mark };

        public string Session { get => Jar.GetValueOrDefault(Sid, ""); set => Jar[Sid] = value; }

        public async Task<HttpResponseMessage> SendAsync(HttpRequestMessage r)
        {
            r.Headers.Add("Cookie", string.Join("; ", Jar.Select(c => c.Key + "=" + c.Value)));
            var answer = await host.Client.SendAsync(r, TestContext.Current.CancellationToken);
            if (answer.Headers.TryGetValues("Set-Cookie", out var all))
                foreach (var header in all)
                {
                    var pair = header.Split(';')[0];
                    var name = pair[..pair.IndexOf('=')];
                    if (pair.Length == name.Length + 1) Jar.Remove(name); else Jar[name] = pair[(name.Length + 1)..];
                }
            return answer;
        }

        public async Task<HttpResponseMessage> PostAsync(string url, params (string, string)[] fields)
        {
            var form = fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)).ToList();
            if (Session.Length > 0) form.Add(new("_token", (await host.Data.ScalarAsync<string>("select form_token from sessions where hash = $1", CancellationToken.None, SessionTokens.Hash(Session)))!));
            var request = new HttpRequestMessage(HttpMethod.Post, url) { Content = new FormUrlEncodedContent(form) };
            request.Headers.Add("Origin", "http://localhost");
            request.Headers.Add("Sec-Fetch-Site", "same-origin");
            return await SendAsync(request);
        }

        /// <summary>An app sends the person to the centre; gives where the page that moves on goes.</summary>
        public async Task<string> AuthorizeAsync(string extra = "")
        {
            var request = new HttpRequestMessage(HttpMethod.Get, host.AuthorizeUrl(extra: extra));
            request.Headers.Add("Sec-Fetch-Site", "same-origin");
            using var answer = await SendAsync(request);
            return IssuerHost.Target(await answer.Content.ReadAsStringAsync());
        }

        public async Task<string> CodeAsync(string extra = "") => IssuerHost.Query(await AuthorizeAsync(extra))["code"];

        /// <summary>The whole sign-in of the app; gives the ID token and the access token.</summary>
        public async Task<IssuerHost.Tokens> SignInAsync()
        {
            using var response = await host.TokenAsync(await CodeAsync());
            Assert.Equal(HttpStatusCode.OK, response.StatusCode);
            using var doc = System.Text.Json.JsonDocument.Parse(await response.Content.ReadAsStringAsync());
            return new(doc.RootElement.GetProperty("id_token").GetString()!, doc.RootElement.GetProperty("access_token").GetString()!);
        }

        /// <summary>"Another account", then a sign-in of that person.</summary>
        public async Task AddAsync(Guid user)
        {
            using var added = await PostAsync("/account-switch", ("do", "add"));
            Assert.Equal("/sign-in", added.Headers.Location!.OriginalString);
            Session = await host.SessionOfAsync(user);
        }

        public async Task SwitchToAsync(Guid user)
        {
            var id = await host.Data.ScalarAsync<Guid>("select id from sessions where user_id = $1", CancellationToken.None, user);
            using var switched = await PostAsync("/account-switch", ("do", "switch"), ("id", id.ToString("D")));
            Assert.Equal("/", switched.Headers.Location!.OriginalString);
        }

        public async Task<string> DeskAsync()
        {
            var request = new HttpRequestMessage(HttpMethod.Get, "/");
            request.Headers.Add("Accept-Language", "en");
            using var answer = await SendAsync(request);
            Assert.Equal(HttpStatusCode.OK, answer.StatusCode);
            return await answer.Content.ReadAsStringAsync();
        }
    }

    private static async Task<(IssuerHost Host, Browser Browser)> StartAsync()
    {
        var host = await IssuerHost.StartAsync();
        await host.Kit.App.Services.GetRequiredService<DeskMemory>().LoadAsync(host.Data, CancellationToken.None);
        return (host, new Browser(host) { Session = await host.SessionOfAsync(OldInstall.MemberId) });
    }

    private static Task<long> OpenAsync(IssuerHost host) => host.CountAsync("select count(*) from oidc_logouts where done_at is null and next_at <= now() + interval '1 second'");

    private static async Task<IReadOnlyList<Guid>> ClosedForAsync(IssuerHost host, Guid user) => await host.Kit.App.Services.GetRequiredService<IssuerFlow>().ClosedAppsAsync(Mark, user);

    private static async Task<string> SidOf(IssuerHost host, string jwt) => IssuerTokens.Claim(await host.VerifyAsync(jwt, lifetime: false), "sid")!;

    [Fact]
    public async Task A_switch_tells_every_app_of_the_first_account_and_the_next_sign_in_there_is_the_second_person()
    {
        var (host, browser) = await StartAsync();
        await using var _ = host;
        var first = await browser.SignInAsync();
        var waiting = await browser.CodeAsync();          // a code on its way when the person switches
        var parked = browser.Session;

        await browser.AddAsync(OldInstall.OwnerId);

        var told = Assert.Single(host.Posted);
        var jwt = await host.VerifyAsync(told.Token, lifetime: false);
        Assert.Equal(await SidOf(host, first.IdToken), IssuerTokens.Claim(jwt, "sid"));
        Assert.Equal(OldInstall.MemberSub.ToString(), jwt.Subject);
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_grants"));
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_tokens"));
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_logouts where browser is not null and result = 'ok'"));
        Assert.Equal(HttpStatusCode.BadRequest, (await host.TokenAsync(waiting)).StatusCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await UserInfoAsync(host, first.AccessToken)).StatusCode);
        // a grant this young is told a second time, and the app stays closed until that token is there too
        host.Clock.Advance(IssuerFlow.SecondTell + TimeSpan.FromSeconds(1));
        await host.DeliverAsync();
        Assert.Empty(await ClosedForAsync(host, OldInstall.OwnerId));

        // the silent sign-in of the app gives the second person
        var second = await browser.SignInAsync();
        Assert.Equal(OldInstall.OwnerSub.ToString(), (await host.VerifyAsync(second.IdToken)).Subject);
        // the kept account answers nothing at the centre
        var kept = browser.Jar[KeptName];
        Assert.NotEqual(parked, kept);
        foreach (var token in new[] { parked, kept })
            Assert.Contains("error=login_required", await new Browser(host) { Session = token }.AuthorizeAsync("&prompt=none"));
    }

    private static Task<HttpResponseMessage> UserInfoAsync(IssuerHost host, string token)
    {
        var request = new HttpRequestMessage(HttpMethod.Get, "/oidc/userinfo");
        request.Headers.Add("Authorization", "Bearer " + token);
        return host.Client.SendAsync(request);
    }

    [Fact]
    public async Task An_app_that_cannot_be_reached_stays_closed_and_is_named_until_it_took_the_token()
    {
        var (host, browser) = await StartAsync();
        await using var _ = host;
        await browser.AddAsync(OldInstall.OwnerId);
        await browser.SignInAsync();          // the app now holds the owner
        host.AppAnswer = () => new HttpResponseMessage(HttpStatusCode.InternalServerError);

        await browser.SwitchToAsync(OldInstall.MemberId);

        Assert.Equal([OldInstall.AppId], await ClosedForAsync(host, OldInstall.MemberId));
        var desk = await browser.DeskAsync();
        Assert.Contains("Still closed because the other account is signed in there: ", desk);
        Assert.DoesNotContain("https://app.example.com", desk);
        Assert.Empty(await ClosedForAsync(host, OldInstall.OwnerId));          // the person the app holds may go there

        // it is never given up, however often it fails
        for (var i = 0; i < 8; i++) { host.Clock.Advance(TimeSpan.FromHours(1)); await host.DeliverAsync(); }
        host.Clock.Advance(TimeSpan.FromDays(10));
        await host.Kit.App.Services.GetRequiredService<IssuerFlow>().PurgeAsync(host.Clock.GetUtcNow());
        Assert.Equal([OldInstall.AppId], await ClosedForAsync(host, OldInstall.MemberId));

        host.AppAnswer = () => new HttpResponseMessage(HttpStatusCode.NoContent);
        host.Clock.Advance(TimeSpan.FromHours(1));
        await host.DeliverAsync();
        Assert.Empty(await ClosedForAsync(host, OldInstall.MemberId));
        Assert.DoesNotContain("Still closed because", await browser.DeskAsync());
    }

    [Fact]
    public async Task Switching_back_works_and_a_late_token_of_the_earlier_switch_names_the_old_session_only()
    {
        var (host, browser) = await StartAsync();
        await using var _ = host;
        var first = await browser.SignInAsync();
        host.AppAnswer = () => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        await browser.AddAsync(OldInstall.OwnerId);          // the app never heard that the member left
        Assert.Equal([OldInstall.AppId], await ClosedForAsync(host, OldInstall.OwnerId));

        await browser.SwitchToAsync(OldInstall.MemberId);
        Assert.Empty(await ClosedForAsync(host, OldInstall.MemberId));
        var again = await browser.SignInAsync();
        Assert.NotEqual(await SidOf(host, first.IdToken), await SidOf(host, again.IdToken));

        host.AppAnswer = () => new HttpResponseMessage(HttpStatusCode.NoContent);
        host.Posted.Clear();
        host.Clock.Advance(TimeSpan.FromHours(1));
        await host.DeliverAsync();
        // a base app ends the sessions of exactly the sid of the token: the new session has another one
        foreach (var (_, token) in host.Posted) Assert.Equal(await SidOf(host, first.IdToken), IssuerTokens.Claim(await host.VerifyAsync(token, lifetime: false), "sid"));
        Assert.NotEmpty(host.Posted);
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_grants"));
    }

    [Fact]
    public async Task A_new_sign_in_of_the_app_on_this_browser_opens_it_again()
    {
        var (host, browser) = await StartAsync();
        await using var _ = host;
        await browser.SignInAsync();
        host.AppAnswer = () => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        await browser.AddAsync(OldInstall.OwnerId);
        await browser.SignInAsync();          // the app had no session of its own any more and took the owner's
        Assert.Empty(await ClosedForAsync(host, OldInstall.OwnerId));
        // the tokens of the member are still delivered, they just keep nothing closed any more
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_logouts where browser is not null"));
        Assert.True(await host.CountAsync("select count(*) from oidc_logouts where done_at is null") > 0);
    }

    [Fact]
    public async Task A_session_that_left_gets_neither_a_code_nor_a_grant()
    {
        var (host, browser) = await StartAsync();
        await using var _ = host;
        var session = await host.Data.ScalarAsync<Guid>("select id from sessions where user_id = $1", CancellationToken.None, OldInstall.MemberId);
        var flow = host.Kit.App.Services.GetRequiredService<IssuerFlow>();
        await host.Data.ExecAsync("update sessions set parked = $2 where id = $1", CancellationToken.None, session, Mark);
        var now = host.Clock.GetUtcNow();
        Assert.False(await flow.IssueCodeAsync(IssuerRules.Hash("made-up"), OldInstall.AppId, OldInstall.MemberId, session, OldInstall.AppReturn, IssuerHost.Challenge, null, "openid", now, now.AddMinutes(1)));
        await using var tx = await SqlTx.BeginAsync(host.Data, CancellationToken.None);
        Assert.False(await IssuerFlow.HoldSessionAsync(tx, session));
    }

    [Fact]
    public async Task A_switch_waits_for_a_grant_that_is_being_made_and_ends_it()
    {
        var (host, browser) = await StartAsync();
        await using var _ = host;
        var session = await host.Data.ScalarAsync<Guid>("select id from sessions where user_id = $1", CancellationToken.None, OldInstall.MemberId);
        await using var tx = await SqlTx.BeginAsync(host.Data, CancellationToken.None);
        Assert.True(await IssuerFlow.HoldSessionAsync(tx, session));
        await IssuerFlow.UpsertGrantAsync(tx, session, OldInstall.AppId, OldInstall.MemberId, OldInstall.MemberSub, "member", host.Clock.GetUtcNow());

        var leaving = browser.PostAsync("/account-switch", ("do", "add"));
        Assert.NotSame(leaving, await Task.WhenAny(leaving, Task.Delay(500)));
        await tx.CommitAsync(CancellationToken.None);

        await leaving;
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_grants"));
        Assert.NotEmpty(host.Posted);
    }

    [Fact]
    public async Task A_sign_out_with_another_account_kept_keeps_an_unreached_app_closed_for_it()
    {
        var (host, browser) = await StartAsync();
        await using var _ = host;
        await browser.AddAsync(OldInstall.OwnerId);
        await browser.SignInAsync();
        host.AppAnswer = () => new HttpResponseMessage(HttpStatusCode.InternalServerError);

        using var out1 = await browser.PostAsync("/sign-out");

        Assert.Equal("/account-switch", out1.Headers.Location!.OriginalString);
        await browser.SwitchToAsync(OldInstall.MemberId);
        Assert.Equal([OldInstall.AppId], await ClosedForAsync(host, OldInstall.MemberId));
    }

    [Fact]
    public async Task An_app_of_the_family_without_an_address_for_logout_tokens_gets_it_and_opens_again()
    {
        var (host, browser) = await StartAsync();
        await using var _ = host;
        await browser.AddAsync(OldInstall.OwnerId);
        await browser.SignInAsync();
        await host.Data.ExecAsync("update oidc_apps set backchannel_uri = null", CancellationToken.None);          // registered by hand, as the apps of the old JulOS were
        await browser.SwitchToAsync(OldInstall.MemberId);
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        await host.DeliverAsync();
        Assert.Empty(host.Posted);
        Assert.Equal([OldInstall.AppId], await ClosedForAsync(host, OldInstall.MemberId));          // for good: nothing would ever be sent

        await host.Data.ExecAsync("update oidc_apps set redirect_uris = array['https://other.example.com/cb', 'https://app.example.com/api/auth/hub/callback'] where id = $1", CancellationToken.None, OldInstall.AppId);
        await host.Data.ExecAsync(Migration036(), CancellationToken.None);

        Assert.Equal("https://app.example.com/api/auth/hub/backchannel-logout", await host.Data.ScalarAsync<string>("select backchannel_uri from oidc_apps where id = $1", CancellationToken.None, OldInstall.AppId));
        Assert.Null(await host.Data.ScalarAsync<string>("select backchannel_uri from oidc_apps where id = $1", CancellationToken.None, OldInstall.BlockedAppId));          // not at the family's path: nothing is guessed
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        await host.DeliverAsync();
        Assert.NotEmpty(host.Posted);
        Assert.Empty(await ClosedForAsync(host, OldInstall.MemberId));
    }

    private static string Migration036()
    {
        using var s = typeof(DeskMemory).Assembly.GetManifestResourceStream("migrations/julos/036_signout_address.sql")!;
        using var r = new StreamReader(s);
        return r.ReadToEnd();
    }

    [Theory]
    [InlineData("https://app.example.com/api/auth/hub/callback", "https://app.example.com/api/auth/hub/backchannel-logout")]
    [InlineData("https://app.example.com:8443/api/auth/hub/callback", "https://app.example.com:8443/api/auth/hub/backchannel-logout")]
    [InlineData("http://app.example.com/api/auth/hub/callback", null)]
    [InlineData("https://app.example.com/api/auth/hub/callback?x=1", null)]
    [InlineData("https://app.example.com/x/api/auth/hub/callback", null)]
    [InlineData("https://app.example.com/cb", null)]
    public void The_address_for_logout_tokens_follows_from_the_sign_in_address_of_the_family_only(string redirect, string? back) =>
        Assert.Equal(back, AppRules.FamilyBackchannel(["https://other.example.com/cb", redirect]));

    // ---- grants that another way queued, refusals, the second token (second reader, 30 Dec) ----

    [Fact]
    public async Task A_grant_queued_by_a_lost_role_or_by_the_sweep_keeps_the_app_closed_for_the_next_person()
    {
        foreach (var sweep in new[] { false, true })
        {
            var (host, browser) = await StartAsync();
            await using var _ = host;
            await browser.SignInAsync();
            host.AppAnswer = () => new HttpResponseMessage(HttpStatusCode.InternalServerError);
            var flow = host.Kit.App.Services.GetRequiredService<IssuerFlow>();
            if (sweep)
            {
                // the session ran out without a sign-out: only the sweep sees it
                await host.Data.ExecAsync("update sessions set last_seen = now() - interval '40 days' where user_id = $1", CancellationToken.None, OldInstall.MemberId);
                await host.DeliverAsync();
            }
            else await flow.EnqueueLogoutsAsync(OldInstall.AppId, OldInstall.MemberId, "role", host.Clock.GetUtcNow());
            Assert.Equal(0, await host.CountAsync("select count(*) from oidc_grants"));
            Assert.Equal([OldInstall.AppId], await ClosedForAsync(host, OldInstall.OwnerId));
        }
    }

    private static async Task<IssuerHost> TwoQueuedAsync()
    {
        var (host, browser) = await StartAsync();
        await browser.SignInAsync();
        browser.Session = await host.SessionOfAsync(OldInstall.MemberId);
        await browser.SignInAsync();
        await host.Kit.App.Services.GetRequiredService<IssuerFlow>().EnqueueLogoutsAsync(OldInstall.AppId, OldInstall.MemberId, "role", host.Clock.GetUtcNow());
        return host;
    }

    [Fact]
    public async Task A_token_an_app_refuses_holds_up_no_other_and_only_an_app_that_cannot_be_reached_is_held_back()
    {
        foreach (var (status, sent) in new[] { (HttpStatusCode.BadRequest, 2), (HttpStatusCode.Forbidden, 2), (HttpStatusCode.InternalServerError, 1), (HttpStatusCode.TooManyRequests, 1) })
        {
            await using var host = await TwoQueuedAsync();
            var first = true;
            host.AppAnswer = () => { var answer = new HttpResponseMessage(first ? status : HttpStatusCode.NoContent); first = false; return answer; };
            await host.DeliverAsync();
            Assert.True(sent == host.Posted.Count, $"{status}: {host.Posted.Count} sent");
            Assert.Equal(1, await host.CountAsync("select count(*) from oidc_logouts where done_at is null and attempts = 1"));
        }
    }

    [Fact]
    public async Task An_app_that_says_the_session_is_unknown_has_nothing_left_to_end()
    {
        foreach (var (status, body, done) in new[] { (HttpStatusCode.Gone, "", true), (HttpStatusCode.BadRequest, "{\"error\":\"unknown_sid\"}", true), (HttpStatusCode.NotFound, "", false), (HttpStatusCode.BadRequest, "{\"error\":\"invalid_request\"}", false) })
        {
            await using var host = await TwoQueuedAsync();
            host.AppAnswer = () => new HttpResponseMessage(status) { Content = new StringContent(body) };
            await host.DeliverAsync();
            Assert.True((done ? 2 : 0) == await host.CountAsync("select count(*) from oidc_logouts where result = 'ok'"), status + " " + body);
        }
    }

    [Fact]
    public async Task The_second_token_of_a_young_grant_keeps_the_app_closed_until_it_is_there()
    {
        var (host, browser) = await StartAsync();
        await using var _ = host;
        await browser.SignInAsync();
        await browser.AddAsync(OldInstall.OwnerId);
        Assert.Equal([OldInstall.AppId], await ClosedForAsync(host, OldInstall.OwnerId));
        host.Clock.Advance(IssuerFlow.SecondTell + TimeSpan.FromSeconds(1));
        await host.DeliverAsync();
        Assert.Empty(await ClosedForAsync(host, OldInstall.OwnerId));
    }

    // ---- the word desk_as, and apps on an older base ----

    [Fact]
    public async Task The_desk_names_the_person_to_the_apps_only_while_several_accounts_are_kept()
    {
        var (host, browser) = await StartAsync();
        await using var _ = host;
        await browser.AddAsync(OldInstall.OwnerId);          // one kept: the member
        var desk = await browser.DeskAsync();
        Assert.Contains($"data-desk-as=\"{OldInstall.OwnerSub}\"", desk);
        Assert.Contains("data-desk-apps=\"", desk);
        Assert.Contains("https://app.example.com", desk);
        var kept = await host.Data.ScalarAsync<Guid>("select id from sessions where parked is not null", CancellationToken.None);
        using var removed = await browser.PostAsync("/account-switch", ("do", "remove"), ("id", kept.ToString("D")));
        Assert.DoesNotContain("data-desk-as", await browser.DeskAsync());
    }

    private sealed class AboutStub(string about) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) =>
            Task.FromResult(new HttpResponseMessage(HttpStatusCode.OK) { Content = new StringContent(about, System.Text.Encoding.UTF8, "application/json") });
    }

    [Theory]
    [InlineData("{\"base\":\"2.0.1-dev.186\",\"embed\":{\"hub\":true}}", true)]
    [InlineData("{\"base\":\"2.0.1-dev.188\",\"embed\":{\"hub\":true,\"deskAs\":true}}", false)]
    [InlineData("{\"name\":\"another platform\"}", false)]
    public async Task An_app_known_to_be_too_old_for_the_word_stays_closed_while_several_accounts_are_kept(string about, bool closed)
    {
        var (host, browser) = await StartAsync();
        await using var _ = host;
        var client = new AboutClient(new AboutHttp { Create = _ => new HttpClient(new AboutStub(about)) }, null);
        await host.Kit.App.Services.GetRequiredService<AboutMemory>().RefreshAsync(client, ["https://app.example.com"], CancellationToken.None);
        Assert.DoesNotContain("app.example.com/\" data-closed", await browser.DeskAsync());
        Assert.DoesNotContain("until it is updated", await browser.DeskAsync());          // one account alone: every app is open
        await browser.AddAsync(OldInstall.OwnerId);
        var desk = await browser.DeskAsync();
        Assert.Equal(closed, desk.Contains("until it is updated"));
        Assert.Equal(!closed, desk.Contains("https://app.example.com"));
    }
}
