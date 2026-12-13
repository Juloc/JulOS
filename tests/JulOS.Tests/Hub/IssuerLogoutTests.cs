using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using JulOS.Hub;
using JulOS.Tests.Import;
using Microsoft.IdentityModel.JsonWebTokens;

namespace JulOS.Tests.Hub;

/// <summary>Ending the session: the app asks (RP-initiated logout), and every end of a session of JulOS, however it comes, becomes a signed logout token to the app that got a token for it (back-channel logout).</summary>
public class IssuerLogoutTests
{
    private static string EndUrl(string hint, string? back = OldInstall.AppLogoutReturn, string state = "bye-1") =>
        $"/oidc/end-session?id_token_hint={Uri.EscapeDataString(hint)}&client_id={OldInstall.AppClientId}" + (back is null ? "" : $"&post_logout_redirect_uri={Uri.EscapeDataString(back)}") + $"&state={state}";

    private static async Task<long> SessionsOfAsync(IssuerHost host, Guid user) => await host.CountAsync("select count(*) from sessions where user_id = $1", user);

    [Fact]
    public async Task The_app_ends_the_session_with_its_hint_and_goes_back_to_its_registered_address_and_every_app_gets_a_signed_logout_token()
    {
        await using var host = await IssuerHost.StartAsync();
        var session = await host.SessionOfAsync(OldInstall.MemberId);
        var tokens = await host.SignInAsync(session);
        var sid = IssuerTokens.Claim(await host.VerifyAsync(tokens.IdToken), "sid");

        using var response = await host.GetAsync(EndUrl(tokens.IdToken), session);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Equal(OldInstall.AppLogoutReturn + "?state=bye-1", IssuerHost.Target(await response.Content.ReadAsStringAsync()));
        Assert.Equal(0, await SessionsOfAsync(host, OldInstall.MemberId));
        Assert.Contains(response.Headers.GetValues("Set-Cookie"), c => c.Contains("=;") || c.Contains("expires=Thu, 01 Jan 1970"));       // the cookie is cleared
        Assert.Equal(1, await host.CountAsync("select count(*) from account_audit where event = 'oidc.signout'"));

        // the worker's round: the app is told, at its entered address and no other
        Assert.Equal(1, await host.DeliverAsync());
        var (url, logout) = Assert.Single(host.Posted);
        Assert.Equal(OldInstall.AppBackchannel, url.ToString());
        var jwt = await host.VerifyAsync(logout, lifetime: true);
        Assert.Equal("logout+jwt", jwt.Typ);
        Assert.Equal(sid, IssuerTokens.Claim(jwt, "sid"));
        Assert.Equal(OldInstall.MemberSub.ToString(), jwt.Subject);
        Assert.True(jwt.TryGetPayloadValue<object>("events", out _));
        Assert.False(jwt.TryGetPayloadValue<object>("nonce", out _));
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_logouts where done_at is not null and result = 'ok'"));
        Assert.Equal(1, await host.CountAsync("select count(*) from account_audit where event = 'oidc.logout.ok'"));
        Assert.Equal(0, await host.DeliverAsync());          // nothing left
    }

    [Fact]
    public async Task A_logout_token_is_no_hint_and_a_page_asks_first()
    {
        await using var host = await IssuerHost.StartAsync();
        var session = await host.SessionOfAsync(OldInstall.MemberId);
        await host.SignInAsync(session);
        var other = await host.SessionOfAsync(OldInstall.MemberId);
        await host.DeliverAsync();           // nothing yet
        await host.SignInAsync(other);
        await host.Data.ExecAsync("delete from sessions where id in (select id from sessions where user_id = $1 order by created_at limit 1)", CancellationToken.None, OldInstall.MemberId);
        await host.DeliverAsync();
        var logoutToken = Assert.Single(host.Posted).Token;

        var to = await host.VisitAsync(EndUrl(logoutToken), other);
        Assert.StartsWith("/oidc/end-session/confirm?", to);
        Assert.Equal(1, await SessionsOfAsync(host, OldInstall.MemberId));          // nobody was signed out
    }

    [Fact]
    public async Task A_hint_of_another_session_of_the_same_person_does_not_sign_out_silently_and_the_question_does_with_the_token_of_the_form()
    {
        await using var host = await IssuerHost.StartAsync();
        var first = await host.SessionOfAsync(OldInstall.MemberId);
        var second = await host.SessionOfAsync(OldInstall.MemberId);
        var tokens = await host.SignInAsync(first);

        var to = await host.VisitAsync(EndUrl(tokens.IdToken), second);
        Assert.StartsWith("/oidc/end-session/confirm?", to);
        Assert.Equal(2, await SessionsOfAsync(host, OldInstall.MemberId));

        // the page asks; its form carries the token of the session (SEC-04)
        using var page = await host.GetAsync(to, second);
        Assert.Equal(HttpStatusCode.OK, page.StatusCode);
        var html = await page.Content.ReadAsStringAsync();
        var token = Regex.Match(html, "name=\"_token\" value=\"([^\"]+)\"").Groups[1].Value;
        Assert.NotEmpty(token);

        using var post = new HttpRequestMessage(HttpMethod.Post, to) { Content = new FormUrlEncodedContent([new("_token", token)]) };
        post.Headers.Add("Cookie", Base.Service.Cookies.SessionName(new Base.Service.AppId(JulOSHost.AppIdValue), https: false) + "=" + second);
        post.Headers.Add("Origin", "http://localhost");
        post.Headers.Add("Sec-Fetch-Site", "same-origin");
        using var done = await host.Client.SendAsync(post);
        Assert.True(done.StatusCode is HttpStatusCode.OK or HttpStatusCode.SeeOther, done.StatusCode.ToString());
        Assert.Contains(OldInstall.AppLogoutReturn, done.StatusCode == HttpStatusCode.OK ? IssuerHost.Target(await done.Content.ReadAsStringAsync()) : done.Headers.Location!.ToString());
        Assert.Equal(1, await SessionsOfAsync(host, OldInstall.MemberId));          // the one that asked
    }

    [Fact]
    public async Task A_post_logout_address_that_is_not_entered_is_never_gone_to_and_without_a_session_there_is_nothing_to_end()
    {
        await using var host = await IssuerHost.StartAsync();
        var session = await host.SessionOfAsync(OldInstall.MemberId);
        var tokens = await host.SignInAsync(session);

        // a valid hint, an address nobody entered: the page of the centre, not the address
        Assert.StartsWith("/oidc/signed-out", await host.VisitAsync(EndUrl(tokens.IdToken, back: "https://evil.example.net/out"), session));
        // no session, no hint: the page of the centre
        Assert.Equal("/oidc/signed-out?client_id=" + OldInstall.AppClientId, await host.VisitAsync($"/oidc/end-session?client_id={OldInstall.AppClientId}", session: null));
    }

    [Fact]
    public async Task A_blocked_app_gets_no_way_back_after_a_sign_out_its_hint_is_no_hint_and_the_page_ends_on_signed_out()
    {
        await using var host = await IssuerHost.StartAsync();
        var session = await host.SessionOfAsync(OldInstall.MemberId);
        var tokens = await host.SignInAsync(session);
        await host.Data.ExecAsync("update oidc_apps set enabled = false where client_id = $1", CancellationToken.None, OldInstall.AppClientId);          // the owner blocked it after the token was issued

        // the door does not end the session on a hint of a blocked app, and does not send the browser to the app: the question page
        var to = await host.VisitAsync(EndUrl(tokens.IdToken), session);
        Assert.StartsWith("/oidc/end-session/confirm?", to);
        Assert.Equal(1, await SessionsOfAsync(host, OldInstall.MemberId));

        // the person says yes: signed out, and the browser ends on the page of the centre, not at the post-logout address
        using var page = await host.GetAsync(to, session);
        var token = Regex.Match(await page.Content.ReadAsStringAsync(), "name=\"_token\" value=\"([^\"]+)\"").Groups[1].Value;
        using var post = new HttpRequestMessage(HttpMethod.Post, to) { Content = new FormUrlEncodedContent([new("_token", token)]) };
        post.Headers.Add("Cookie", Base.Service.Cookies.SessionName(new Base.Service.AppId(JulOSHost.AppIdValue), https: false) + "=" + session);
        post.Headers.Add("Origin", "http://localhost");
        post.Headers.Add("Sec-Fetch-Site", "same-origin");
        using var done = await host.Client.SendAsync(post);
        Assert.Equal(HttpStatusCode.SeeOther, done.StatusCode);
        Assert.StartsWith("/oidc/signed-out", done.Headers.Location!.OriginalString);
        Assert.DoesNotContain("app.example.com", done.Headers.Location.OriginalString);
        Assert.Equal(0, await SessionsOfAsync(host, OldInstall.MemberId));
        Assert.True(IssuerRules.PostLogoutTarget(null, OldInstall.AppLogoutReturn) is null);
    }

    [Fact]
    public async Task The_signed_out_page_answers_without_a_session_with_its_heading_and_offers_the_way_back_only_for_a_known_app()
    {
        await using var host = await IssuerHost.StartAsync();
        // a stored key that cannot be read (the walkthrough's seed holds such filler rows): it made this page answer 500, because the page read the keys before it looked for a hint
        await host.Data.ExecAsync("insert into oidc_keys (id, kid, alg, public_key, private_sealed, created_at, retired_at) values ($1, 'broken-kid', 'ES256', '\\x00'::bytea, null, now() - interval '2 days', now() - interval '1 day')", CancellationToken.None, Guid.NewGuid());
        foreach (var url in new[] { "/oidc/signed-out", "/oidc/signed-out?client_id=" + OldInstall.AppClientId })
        {
            using var response = await host.GetAsync(url, session: null);
            var html = await response.Content.ReadAsStringAsync();
            Assert.True(response.StatusCode == HttpStatusCode.OK, url + ": " + response.StatusCode + " " + html);
            Assert.Contains("<h1", html);          // the heading is in the page itself, not made by script (PAGE-01)
        }
    }

    [Fact]
    public async Task A_session_that_ends_in_any_other_way_is_told_to_the_apps_too_and_a_failure_is_tried_again_with_waiting_in_between()
    {
        await using var host = await IssuerHost.StartAsync();
        await host.SignInAsync(await host.SessionOfAsync(OldInstall.MemberId));
        await host.Data.ExecAsync("delete from sessions where user_id = $1", CancellationToken.None, OldInstall.MemberId);          // a device removed, an expiry, a blocked person: all are the same row going

        host.AppAnswer = () => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        Assert.Equal(1, await host.DeliverAsync());
        Assert.Single(host.Posted);
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_logouts where done_at is null and attempts = 1 and result = 'failed'"));
        Assert.Equal(0, await host.DeliverAsync());          // not due yet (10 seconds)

        host.Clock.Advance(TimeSpan.FromSeconds(11));
        host.AppAnswer = () => new HttpResponseMessage(HttpStatusCode.NoContent);
        Assert.Equal(1, await host.DeliverAsync());
        Assert.Equal(2, host.Posted.Count);
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_logouts where done_at is not null and result = 'ok'"));
    }

    [Fact]
    public async Task After_five_failed_tries_the_entry_is_given_up_and_the_history_says_so()
    {
        await using var host = await IssuerHost.StartAsync();
        await host.SignInAsync(await host.SessionOfAsync(OldInstall.MemberId));
        await host.Data.ExecAsync("delete from sessions", CancellationToken.None);
        host.AppAnswer = () => new HttpResponseMessage(HttpStatusCode.BadGateway);
        for (var i = 0; i < 5; i++) { await host.DeliverAsync(); host.Clock.Advance(TimeSpan.FromMinutes(31)); }
        Assert.Equal(5, host.Posted.Count);
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_logouts where done_at is not null and result = 'failed'"));
        Assert.Equal(1, await host.CountAsync("select count(*) from account_audit where event = 'oidc.logout.failed'"));
        Assert.Equal(0, await host.DeliverAsync());
    }

    [Fact]
    public async Task A_dead_app_with_many_entries_does_not_starve_the_logout_token_of_another_app_and_is_asked_once_per_wait()
    {
        await using var host = await IssuerHost.StartAsync();
        var live = Guid.Parse("66666666-0000-4000-8000-0000000000b1");
        await host.Data.ExecAsync("insert into oidc_apps (id, name, client_id, secret_hash, redirect_uris, backchannel_uri, roles) values ($1, 'Live App', 'dddddddddddddddddddddddddddddddd', 'seed-filler-hash', array['https://live.example.com/cb'], 'https://live.example.com/bc', array['member'])", CancellationToken.None, live);
        // 60 entries of the dead app (the older ones) and one of the living app, as a blocked app with many sessions leaves them
        await host.Data.ExecAsync("insert into oidc_logouts (app_id, sub, user_name, sid, reason, created_at, next_at) select $1, gen_random_uuid(), 'person-' || g, 'sid-' || g, 'app_blocked', $2, $2 from generate_series(1, 60) g", CancellationToken.None, OldInstall.AppId, host.Clock.GetUtcNow());
        await host.Data.ExecAsync("insert into oidc_logouts (app_id, sub, user_name, sid, reason, created_at, next_at) values ($1, gen_random_uuid(), 'person-live', 'sid-live', 'app_blocked', $2, $2)", CancellationToken.None, live, host.Clock.GetUtcNow());
        host.Forward = request => Task.FromResult(new HttpResponseMessage(request.RequestUri!.Host == "live.example.com" ? HttpStatusCode.NoContent : HttpStatusCode.InternalServerError));

        await host.DeliverAsync();
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_logouts where app_id = $1 and done_at is not null and result = 'ok'", live));          // in the first round
        Assert.Equal(1, host.Posted.Count(p => p.Url.Host == "app.example.com"));                    // the dead app was tried with one entry only
        Assert.Equal(60, await host.CountAsync("select count(*) from oidc_logouts where app_id = $1 and done_at is null and next_at > $2", OldInstall.AppId, host.Clock.GetUtcNow()));          // the others wait with it, none counted a try
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_logouts where app_id = $1 and attempts = 1", OldInstall.AppId));
        Assert.Equal(0, await host.DeliverAsync());          // the next round has nothing due: the dead app is not asked again before its wait is over
    }

    [Fact]
    public async Task An_app_without_a_logout_address_gets_nothing_and_the_entry_is_done()
    {
        await using var host = await IssuerHost.StartAsync();
        await host.SignInAsync(await host.SessionOfAsync(OldInstall.MemberId));
        await host.Data.ExecAsync("update oidc_apps set backchannel_uri = null; delete from sessions", CancellationToken.None);
        Assert.Equal(1, await host.DeliverAsync());
        Assert.Empty(host.Posted);
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_logouts where done_at is not null and result = 'no_uri'"));
    }

    [Fact]
    public async Task A_stored_logout_address_that_is_not_allowed_any_more_is_never_called()
    {
        await using var host = await IssuerHost.StartAsync();
        await host.SignInAsync(await host.SessionOfAsync(OldInstall.MemberId));
        await host.Data.ExecAsync("update oidc_apps set backchannel_uri = 'http://192.0.2.9/out'; delete from sessions", CancellationToken.None);          // http and not the same machine: not allowed
        Assert.Equal(1, await host.DeliverAsync());
        Assert.Empty(host.Posted);
        Assert.Equal(1, await host.CountAsync("select count(*) from account_audit where event = 'oidc.logout.failed'"));
    }

    [Fact]
    public async Task Nothing_is_sent_for_a_person_who_gave_no_app_a_token_and_a_live_session_is_left_alone()
    {
        await using var host = await IssuerHost.StartAsync();
        await host.SessionOfAsync(OldInstall.OwnerId);          // signed in at JulOS only
        var live = await host.SessionOfAsync(OldInstall.MemberId);
        await host.SignInAsync(live);
        Assert.Equal(0, await host.DeliverAsync());
        Assert.Empty(host.Posted);
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_grants"));
    }
}
