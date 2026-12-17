using System.Net;
using Base.Data;
using System.Text.Json;
using JulOS.Hub;
using JulOS.Tests.Import;

namespace JulOS.Tests.Hub;

/// <summary>
/// Step 3b of docs/ON-BASE.md: the sign-in centre against a real PostgreSQL, on the database of an imported made-up old JulOS. The doors are driven the way an app and a browser drive them (the cookie of the session, the page that moves on, the exchange of the code),
/// and the tokens are checked the way an app checks them: the signature against <c>/oidc/jwks</c>.
/// </summary>
public class IssuerFlowTests
{
    [Fact]
    public async Task A_member_signs_in_and_the_app_gets_the_old_sub_the_role_of_the_app_and_a_token_signed_by_the_old_key()
    {
        await using var host = await IssuerHost.StartAsync();
        var tokens = await host.SignInAsync(await host.SessionOfAsync(OldInstall.MemberId));

        var id = await host.VerifyAsync(tokens.IdToken);
        Assert.Equal(OldInstall.ActiveKid, id.Kid);                                        // the key of the old centre, carried by the import
        Assert.Equal(OldInstall.MemberSub.ToString(), id.Subject);                         // the person is the same one for the app
        Assert.Equal("editor", IssuerTokens.Claim(id, "role"));                            // the role the old centre gave in this app
        Assert.Equal("test-member", IssuerTokens.Claim(id, "name"));
        Assert.Equal("nonce-1", IssuerTokens.Claim(id, "nonce"));
        Assert.Equal(300, id.GetPayloadValue<long>("exp") - id.GetPayloadValue<long>("iat"));
        Assert.False(string.IsNullOrEmpty(IssuerTokens.Claim(id, "sid")));
        Assert.Equal(["pwd", "otp"], id.GetPayloadValue<string[]>("amr"));

        // the access token opens userinfo, and nothing else
        using var request = new HttpRequestMessage(HttpMethod.Get, "/oidc/userinfo");
        request.Headers.Add("Authorization", "Bearer " + tokens.AccessToken);
        using var info = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, info.StatusCode);
        using var doc = JsonDocument.Parse(await info.Content.ReadAsStringAsync());
        Assert.Equal(OldInstall.MemberSub.ToString(), doc.RootElement.GetProperty("sub").GetString());
        Assert.Equal("editor", doc.RootElement.GetProperty("role").GetString());
        using var anonymous = await host.Client.GetAsync("/oidc/userinfo");
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
    }

    [Fact]
    public async Task The_owner_is_admin_in_every_app_and_keeps_their_old_sub()
    {
        await using var host = await IssuerHost.StartAsync();
        var id = await host.VerifyAsync((await host.SignInAsync(await host.SessionOfAsync(OldInstall.OwnerId))).IdToken);
        Assert.Equal(OldInstall.OwnerSub.ToString(), id.Subject);
        Assert.Equal("admin", IssuerTokens.Claim(id, "role"));
    }

    [Fact]
    public async Task The_scope_decides_whether_the_name_is_in_the_token_and_the_access_token_is_the_scope_the_app_asked_for()
    {
        await using var host = await IssuerHost.StartAsync();
        var session = await host.SessionOfAsync(OldInstall.MemberId);
        var to = await host.VisitAsync(host.AuthorizeUrl(scope: "openid"), session);
        using var response = await host.TokenAsync(IssuerHost.Query(to)["code"]);
        using var doc = JsonDocument.Parse(await response.Content.ReadAsStringAsync());
        var id = await host.VerifyAsync(doc.RootElement.GetProperty("id_token").GetString()!);
        Assert.Null(IssuerTokens.Claim(id, "name"));
        Assert.Equal("openid", doc.RootElement.GetProperty("scope").GetString());
    }

    [Fact]
    public async Task The_window_a_cross_site_frame_opens_keeps_its_opener_on_authorize_and_the_sign_in_that_returns_there_and_no_other_page_does()
    {
        // decision 759 of the base: a popup that passes one document with COOP same-origin loses window.opener for good
        await using var host = await IssuerHost.StartAsync();
        static string Coop(HttpResponseMessage r) => string.Join(",", r.Headers.GetValues("Cross-Origin-Opener-Policy"));
        using var authorize = await host.Client.GetAsync(host.AuthorizeUrl());
        Assert.Equal("unsafe-none", Coop(authorize));
        // a visit from another site is bounced once through authorize itself (decision 114), and that answer keeps the opener too
        var bounce = IssuerHost.Target(await authorize.Content.ReadAsStringAsync());
        Assert.Contains("_bounced=1", bounce);
        using var again = await host.Client.GetAsync(bounce);
        Assert.Equal("unsafe-none", Coop(again));
        var signIn = IssuerHost.Target(await again.Content.ReadAsStringAsync());
        Assert.StartsWith("/sign-in?next=", signIn);
        using var page = await host.Client.GetAsync(signIn);
        Assert.Equal("unsafe-none", Coop(page));
        using var other = await host.Client.GetAsync("/sign-in?next=%2Fcentre");
        Assert.Equal("same-origin", Coop(other));
        using var problem = await host.Client.GetAsync("/oidc/problem?c=bad_request");
        Assert.Equal("same-origin", Coop(problem));
    }

    [Fact]
    public async Task Without_a_session_the_person_is_sent_to_the_sign_in_of_the_base_and_back_to_this_very_request()
    {
        await using var host = await IssuerHost.StartAsync();
        // a visit from the app arrives without the cookie (it is SameSite=Strict): once through a page of ours, with the mark
        using var first = new HttpRequestMessage(HttpMethod.Get, host.AuthorizeUrl());
        first.Headers.Add("Sec-Fetch-Site", "cross-site");
        var bounce = IssuerHost.Target(await (await host.Client.SendAsync(first)).Content.ReadAsStringAsync());
        Assert.Contains("_bounced=1", bounce);
        var next = IssuerHost.Target(await (await host.Client.GetAsync(bounce)).Content.ReadAsStringAsync());
        Assert.StartsWith("/sign-in?next=", next);
        var back = Uri.UnescapeDataString(next["/sign-in?next=".Length..]);
        Assert.StartsWith("/oidc/authorize?client_id=" + OldInstall.AppClientId, back);
        Assert.DoesNotContain("_bounced", back);
        Assert.Equal(host.AuthorizeUrl(), back);

        // with prompt=none the app hears it at once, at its own address, with the issuer
        var silent = await host.VisitAsync(host.AuthorizeUrl(extra: "&prompt=none"), session: null);
        var q = IssuerHost.Query(silent);
        Assert.StartsWith(OldInstall.AppReturn + "?", silent);
        Assert.Equal("login_required", q["error"]);
        Assert.Equal("state-1", q["state"]);
        Assert.Equal(OldInstall.IssuerAddress, q["iss"]);

        // prompt=none from another site is bounced once too (the cookie may have been withheld), and only the second request says login_required, with the state
        using var cross = new HttpRequestMessage(HttpMethod.Get, host.AuthorizeUrl(extra: "&prompt=none"));
        cross.Headers.Add("Sec-Fetch-Site", "cross-site");
        var silentBounce = IssuerHost.Target(await (await host.Client.SendAsync(cross)).Content.ReadAsStringAsync());
        Assert.Contains("_bounced=1", silentBounce);
        var after = IssuerHost.Target(await (await host.Client.GetAsync(silentBounce)).Content.ReadAsStringAsync());
        Assert.StartsWith(OldInstall.AppReturn + "?", after);
        Assert.Equal("login_required", IssuerHost.Query(after)["error"]);
        Assert.Equal("state-1", IssuerHost.Query(after)["state"]);
    }

    [Fact]
    public async Task The_authorize_answers_may_be_framed_by_JulOS_itself_so_an_app_in_a_desk_window_can_sign_in_and_by_nobody_else()
    {
        await using var host = await IssuerHost.StartAsync();
        using var first = new HttpRequestMessage(HttpMethod.Get, host.AuthorizeUrl());
        first.Headers.Add("Sec-Fetch-Site", "cross-site");
        using var answer = await host.Client.SendAsync(first);
        var csp = string.Join(";", answer.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("frame-ancestors 'self'", csp);
        Assert.DoesNotContain("frame-ancestors 'none'", csp);
        Assert.False(answer.Headers.Contains("X-Frame-Options"));
        // the sign-in page it goes on to may be framed by JulOS itself (a desk window whose session ended shows the sign-in, base decision 502), by nobody else
        using var signIn = await host.Client.GetAsync("/sign-in");
        var signInCsp = string.Join(";", signIn.Headers.GetValues("Content-Security-Policy"));
        Assert.Contains("frame-ancestors 'self'", signInCsp);
        Assert.DoesNotContain("frame-ancestors *", signInCsp);
    }

    [Fact]
    public async Task The_code_and_the_state_come_back_with_the_issuer_and_the_code_is_not_stored_in_the_clear()
    {
        await using var host = await IssuerHost.StartAsync();
        var to = await host.VisitAsync(host.AuthorizeUrl(), await host.SessionOfAsync(OldInstall.MemberId));
        var q = IssuerHost.Query(to);
        Assert.Equal("state-1", q["state"]);
        Assert.Equal(OldInstall.IssuerAddress, q["iss"]);
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_codes"));
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_codes where hash = $1", q["code"]));
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_codes where hash = $1", IssuerRules.Hash(q["code"])));
    }

    // ---- the address of the app ----

    [Theory]
    [InlineData("https://app.example.com/signin-callback/")]      // not exactly the entered address
    [InlineData("https://app.example.com/signin-callback?x=1")]
    [InlineData("https://evil.example.net/signin-callback")]
    [InlineData("")]
    public async Task A_return_address_that_is_not_entered_exactly_gets_an_error_page_and_never_a_redirect_to_it(string redirect)
    {
        await using var host = await IssuerHost.StartAsync();
        var to = await host.VisitAsync(host.AuthorizeUrl(redirect: redirect), await host.SessionOfAsync(OldInstall.MemberId));
        Assert.Equal("/oidc/problem?c=bad_request", to);
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_codes"));
    }

    [Theory]
    [InlineData(OldInstall.BlockedClientId)]       // an app that is switched off
    [InlineData("00000000000000000000000000000000")]
    public async Task A_blocked_and_an_unknown_app_look_the_same_and_get_no_code(string clientId)
    {
        await using var host = await IssuerHost.StartAsync();
        var to = await host.VisitAsync(host.AuthorizeUrl(clientId: clientId, redirect: "https://blocked.example.com/cb"), await host.SessionOfAsync(OldInstall.MemberId));
        Assert.Equal("/oidc/problem?c=bad_request", to);
    }

    [Fact]
    public async Task The_error_page_shows_text_and_gives_nothing_away()
    {
        await using var host = await IssuerHost.StartAsync();
        using var page = await host.Client.GetAsync("/oidc/problem?c=bad_request");
        Assert.Equal(HttpStatusCode.BadRequest, page.StatusCode);          // a page for a person, and an error for whoever asks by machine
        var html = await page.Content.ReadAsStringAsync();
        Assert.DoesNotContain("app.example.com", html);
        Assert.DoesNotContain("oidc.problem", html);           // a text, not a key
    }

    // ---- PKCE ----

    [Theory]
    [InlineData("&code_challenge_method=plain")]
    public async Task Plain_pkce_is_refused_and_the_error_goes_to_the_checked_address(string tail)
    {
        await using var host = await IssuerHost.StartAsync();
        var to = await host.VisitAsync(host.AuthorizeUrl().Replace("&code_challenge_method=S256", "") + tail, await host.SessionOfAsync(OldInstall.MemberId));
        Assert.StartsWith(OldInstall.AppReturn + "?", to);
        Assert.Equal("invalid_request", IssuerHost.Query(to)["error"]);
        Assert.Equal("state-1", IssuerHost.Query(to)["state"]);
    }

    [Fact]
    public async Task A_request_without_a_challenge_is_refused()
    {
        await using var host = await IssuerHost.StartAsync();
        var url = host.AuthorizeUrl().Replace("&code_challenge=" + IssuerHost.Challenge, "");
        var to = await host.VisitAsync(url, await host.SessionOfAsync(OldInstall.MemberId));
        Assert.Equal("invalid_request", IssuerHost.Query(to)["error"]);
        Assert.DoesNotContain("code=", to);
    }

    [Fact]
    public async Task A_wrong_verifier_burns_the_code_and_the_right_one_cannot_be_tried_afterwards()
    {
        await using var host = await IssuerHost.StartAsync();
        var code = await host.CodeAsync(await host.SessionOfAsync(OldInstall.MemberId));
        using var wrong = await host.TokenAsync(code, verifier: new string('x', 50));
        Assert.Equal(HttpStatusCode.BadRequest, wrong.StatusCode);
        Assert.Contains("invalid_grant", await wrong.Content.ReadAsStringAsync());
        using var right = await host.TokenAsync(code);
        Assert.Equal(HttpStatusCode.BadRequest, right.StatusCode);
        Assert.Contains("invalid_grant", await right.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_missing_verifier_and_another_return_address_are_refused_for_the_code_that_was_issued()
    {
        await using var host = await IssuerHost.StartAsync();
        var session = await host.SessionOfAsync(OldInstall.MemberId);
        using var noVerifier = await host.TokenAsync(await host.CodeAsync(session), verifier: null);
        Assert.Equal(HttpStatusCode.BadRequest, noVerifier.StatusCode);
        using var other = await host.TokenAsync(await host.CodeAsync(session), redirect: "https://app.example.com/other");
        Assert.Equal(HttpStatusCode.BadRequest, other.StatusCode);
    }

    // ---- the login of the app ----

    [Fact]
    public async Task A_wrong_secret_is_refused_with_401_and_the_same_words_as_an_unknown_app_and_the_code_stays_valid()
    {
        await using var host = await IssuerHost.StartAsync();
        var code = await host.CodeAsync(await host.SessionOfAsync(OldInstall.MemberId));
        using var wrong = await host.TokenAsync(code, secret: "not-the-secret");
        Assert.Equal(HttpStatusCode.Unauthorized, wrong.StatusCode);
        Assert.Contains("invalid_client", await wrong.Content.ReadAsStringAsync());
        using var right = await host.TokenAsync(code);          // the wrong login did not touch the code
        Assert.Equal(HttpStatusCode.OK, right.StatusCode);
    }

    [Fact]
    public async Task The_app_may_log_in_with_basic_and_the_answer_is_never_kept()
    {
        await using var host = await IssuerHost.StartAsync();
        using var response = await host.TokenAsync(await host.CodeAsync(await host.SessionOfAsync(OldInstall.MemberId)), basic: true);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        Assert.Contains("no-store", response.Headers.CacheControl!.ToString());
    }

    [Fact]
    public async Task A_code_that_is_presented_a_second_time_revokes_what_came_of_it_and_the_session_of_the_app_is_ended()
    {
        await using var host = await IssuerHost.StartAsync();
        var session = await host.SessionOfAsync(OldInstall.MemberId);
        var code = await host.CodeAsync(session);
        using var first = await host.TokenAsync(code);
        using var doc = JsonDocument.Parse(await first.Content.ReadAsStringAsync());
        var access = doc.RootElement.GetProperty("access_token").GetString()!;

        using var again = await host.TokenAsync(code);
        Assert.Equal(HttpStatusCode.BadRequest, again.StatusCode);
        using var request = new HttpRequestMessage(HttpMethod.Get, "/oidc/userinfo");
        request.Headers.Add("Authorization", "Bearer " + access);
        using var info = await host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.Unauthorized, info.StatusCode);          // the access token is gone
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_logouts where reason = 'code_reused' and done_at is null"));
        Assert.Equal(1, await host.CountAsync("select count(*) from account_audit where event = 'oidc.code_reused'"));
    }

    [Fact]
    public async Task A_code_lives_sixty_seconds()
    {
        await using var host = await IssuerHost.StartAsync();
        var code = await host.CodeAsync(await host.SessionOfAsync(OldInstall.MemberId));
        host.Clock.Advance(TimeSpan.FromSeconds(61));
        using var late = await host.TokenAsync(code);
        Assert.Equal(HttpStatusCode.BadRequest, late.StatusCode);
        Assert.Contains("invalid_grant", await late.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task A_code_is_not_redeemed_when_the_session_that_made_it_has_ended_in_the_meantime()
    {
        await using var host = await IssuerHost.StartAsync();
        var code = await host.CodeAsync(await host.SessionOfAsync(OldInstall.MemberId));
        await host.Data.ExecAsync("delete from sessions", CancellationToken.None);
        using var response = await host.TokenAsync(code);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---- who may come in ----

    [Fact]
    public async Task Without_a_role_in_the_app_there_is_no_code_and_a_page_says_so()
    {
        await using var host = await IssuerHost.StartAsync();
        var guest = await host.SessionOfAsync(OldInstall.GuestId);           // has a role only in the blocked app
        var to = await host.VisitAsync(host.AuthorizeUrl(), guest);
        Assert.Equal("/oidc/no-access?client_id=" + OldInstall.AppClientId, to);
        Assert.Equal(0, await host.CountAsync("select count(*) from oidc_codes"));

        var silent = await host.VisitAsync(host.AuthorizeUrl(extra: "&prompt=none"), guest);
        Assert.Equal("access_denied", IssuerHost.Query(silent)["error"]);
    }

    [Fact]
    public async Task A_role_taken_away_between_the_code_and_the_exchange_stops_the_exchange()
    {
        await using var host = await IssuerHost.StartAsync();
        var code = await host.CodeAsync(await host.SessionOfAsync(OldInstall.MemberId));
        await host.Data.ExecAsync("delete from oidc_roles", CancellationToken.None);
        using var response = await host.TokenAsync(code);
        Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode);
    }

    // ---- nobody is asked to sign in again (decision 117) ----

    [Fact]
    public async Task max_age_and_prompt_login_never_ask_the_person_to_sign_in_again_the_code_is_issued_and_a_bad_max_age_is_refused()
    {
        await using var host = await IssuerHost.StartAsync();
        var session = await host.SessionOfAsync(OldInstall.MemberId);
        host.Clock.Advance(TimeSpan.FromMinutes(10));

        Assert.StartsWith(OldInstall.AppReturn + "?code=", await host.VisitAsync(host.AuthorizeUrl(extra: "&max_age=60"), session));
        Assert.StartsWith(OldInstall.AppReturn + "?code=", await host.VisitAsync(host.AuthorizeUrl(extra: "&prompt=login"), session));
        Assert.StartsWith(OldInstall.AppReturn + "?code=", await host.VisitAsync(host.AuthorizeUrl(extra: "&max_age=60&prompt=none"), session));
        // the form is still checked
        Assert.Equal("invalid_request", IssuerHost.Query(await host.VisitAsync(host.AuthorizeUrl(extra: "&max_age=-1"), session))["error"]);
    }

    // ---- discovery, keys and the switch ----

    [Fact]
    public async Task The_discovery_document_and_the_keys_tell_an_app_what_it_needs_and_no_private_part()
    {
        await using var host = await IssuerHost.StartAsync();
        using var discovery = JsonDocument.Parse(await host.Client.GetStringAsync("/.well-known/openid-configuration"));
        var d = discovery.RootElement;
        Assert.Equal(OldInstall.IssuerAddress, d.GetProperty("issuer").GetString());
        Assert.Equal(OldInstall.IssuerAddress + "/oidc/authorize", d.GetProperty("authorization_endpoint").GetString());
        Assert.Equal(OldInstall.IssuerAddress + "/oidc/token", d.GetProperty("token_endpoint").GetString());
        Assert.Equal(OldInstall.IssuerAddress + "/oidc/jwks", d.GetProperty("jwks_uri").GetString());
        Assert.Equal(["S256"], d.GetProperty("code_challenge_methods_supported").EnumerateArray().Select(e => e.GetString()).ToArray());

        var jwks = await host.Client.GetStringAsync("/oidc/jwks");
        Assert.DoesNotContain("\"d\"", jwks);
        var kids = (await host.JwksAsync()).Keys.Select(k => k.Kid).ToArray();
        Assert.Contains(OldInstall.ActiveKid, kids);
        // the old retired key was retired months ago: its tokens have long expired, so it is no longer published (it stays in the table until the purge)
        Assert.DoesNotContain(OldInstall.RetiredKid, kids);
        Assert.Equal(2, await host.CountAsync("select count(*) from oidc_keys"));
    }

    [Fact]
    public async Task A_key_row_whose_bytes_are_not_a_key_is_left_out_and_the_keys_and_the_sign_in_go_on()
    {
        await using var host = await IssuerHost.StartAsync();
        // a recently retired key (it would be published) whose public part is one zero byte: once this made every read of the keys throw
        await host.Data.ExecAsync("insert into oidc_keys (id, kid, alg, public_key, private_sealed, created_at, retired_at) values ($1, 'broken-kid', 'ES256', '\\x00'::bytea, null, now() - interval '2 days', now() - interval '1 day')",
            CancellationToken.None, Guid.NewGuid());

        var kids = (await host.JwksAsync()).Keys.Select(k => k.Kid).ToArray();
        Assert.Contains(OldInstall.ActiveKid, kids);
        Assert.DoesNotContain("broken-kid", kids);
        Assert.Equal(3, await host.CountAsync("select count(*) from oidc_keys"));          // nothing is deleted
    }

    [Fact]
    public async Task Without_an_issuer_address_the_centre_is_off_everywhere()
    {
        await using var host = await IssuerHost.StartAsync(withIssuer: false);
        using var discovery = await host.Client.GetAsync("/.well-known/openid-configuration");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, discovery.StatusCode);
        using var jwks = await host.Client.GetAsync("/oidc/jwks");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, jwks.StatusCode);
        Assert.Equal("/oidc/problem?c=unavailable", await host.VisitAsync(host.AuthorizeUrl(), await host.SessionOfAsync(OldInstall.MemberId)));
        using var token = await host.TokenAsync("any-code");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, token.StatusCode);
    }

    [Fact]
    public async Task The_doors_do_not_answer_to_the_browser_of_another_site()
    {
        await using var host = await IssuerHost.StartAsync();
        using var discovery = await host.Client.GetAsync("/.well-known/openid-configuration");
        Assert.False(discovery.Headers.Contains("Access-Control-Allow-Origin"));
        using var request = new HttpRequestMessage(HttpMethod.Options, "/oidc/token");
        request.Headers.Add("Origin", "https://app.example.com");
        request.Headers.Add("Access-Control-Request-Method", "POST");
        using var preflight = await host.Client.SendAsync(request);
        Assert.False(preflight.Headers.Contains("Access-Control-Allow-Origin"));
    }
}
