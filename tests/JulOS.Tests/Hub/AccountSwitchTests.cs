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
        Assert.Contains("stays closed here until the other account is signed out there", desk);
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
        Assert.DoesNotContain("stays closed here", await browser.DeskAsync());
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
}
