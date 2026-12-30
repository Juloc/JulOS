using System.Net;
using Base.Data;
using JulOS.Hub;
using JulOS.Tests.Import;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;

namespace JulOS.Tests.Hub;

/// <summary>
/// The end of a person's ACCESS to an app (the role taken, the person blocked or deleted) is told to the app by the claim <c>access_ended</c> of the logout token, so the app ends keys and links too and not only sessions.
/// An ordinary end of a session (sign-out, account switch, ended session, new password) never carries it. Through the real pages of the owner, on the made-up old install.
/// </summary>
public class AccessEndedTests
{
    private const string OtherBackchannel = "https://other.example.com/backchannel-logout";

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> PostAsync(IssuerHost host, string session, string path, params (string, string)[] fields)
    {
        async Task<(HttpStatusCode, string, string?)> Send(string to, (string, string)[] body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, to) { Content = new FormUrlEncodedContent(body.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))) };
            request.Headers.Add("Cookie", Base.Service.Cookies.SessionName(new Base.Service.AppId(JulOSHost.AppIdValue), https: false) + "=" + session);
            request.Headers.Add("Origin", "http://localhost");
            request.Headers.Add("X-Base", "1");
            using var response = await host.Client.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.Location?.OriginalString);
        }
        var answer = await Send(path, fields);
        if (!ReallyKit.IsReally(answer.Item1, answer.Item2)) return answer;
        var (action, question) = ReallyKit.Question(answer.Item2);
        return await Send(action, question);
    }

    private static async Task OwnerPostsAsync(IssuerHost host, string path, params (string, string)[] fields)
    {
        var (status, html, _) = await PostAsync(host, await host.SessionOfAsync(OldInstall.OwnerId), path, fields);
        Assert.True(status is HttpStatusCode.OK or HttpStatusCode.SeeOther, $"{path}: {status} {html}");
    }

    private static Task TakeRoleAsync(IssuerHost host) => OwnerPostsAsync(host, $"/centre/apps/{OldInstall.AppId}/roles/{OldInstall.MemberId}", ("role", ""));

    /// <summary>A second connected app the member has no role in.</summary>
    private static async Task<Guid> OtherAppAsync(IssuerHost host) => (await host.Data.ScalarAsync<Guid>(
        "insert into oidc_apps (name, client_id, secret_hash, redirect_uris, backchannel_uri, roles) values ('Other', 'other-client', 'x', array['https://other.example.com/cb'], $1, array['member']) returning id", CancellationToken.None, OtherBackchannel));

    /// <summary>Delivers everything that is due (the grants of ended sessions first) and gives the tokens that were posted, read.</summary>
    private static async Task<List<(string Url, JsonWebToken Token)>> ToldAsync(IssuerHost host)
    {
        await host.DeliverAsync();
        return [.. host.Posted.Select(p => (p.Url.ToString(), new JsonWebToken(p.Token)))];
    }

    private static bool Ended(JsonWebToken t) => t.TryGetPayloadValue<bool>("access_ended", out var ended) && ended;

    private static async Task<List<(string Url, JsonWebToken Token)>> EndedAsync(IssuerHost host) => [.. (await ToldAsync(host)).Where(t => Ended(t.Token))];

    [Fact]
    public async Task A_role_taken_tells_the_app_once_that_the_access_ended_also_with_two_sessions()
    {
        await using var host = await IssuerHost.StartAsync();
        await OtherAppAsync(host);
        await host.SignInAsync(await host.SessionOfAsync(OldInstall.MemberId));
        await host.SignInAsync(await host.SessionOfAsync(OldInstall.MemberId));

        await TakeRoleAsync(host);

        var (url, token) = Assert.Single(await EndedAsync(host));          // one per app and person, and none for the other app
        Assert.Equal(OldInstall.AppBackchannel, url);
        Assert.Equal(OldInstall.MemberSub.ToString(), token.Subject);
        Assert.False(token.TryGetPayloadValue<string>("sid", out _));
        await host.VerifyAsync(token.EncodedToken, lifetime: true);
        Assert.Equal(2, host.Posted.Count(p => !Ended(new JsonWebToken(p.Token))));          // the two sessions end as before
    }

    [Fact]
    public async Task A_person_without_a_session_at_the_app_is_told_too()
    {
        await using var host = await IssuerHost.StartAsync();
        await TakeRoleAsync(host);
        var (url, token) = Assert.Single(await ToldAsync(host));
        Assert.Equal(OldInstall.AppBackchannel, url);
        Assert.True(Ended(token));
        Assert.Equal(OldInstall.MemberSub.ToString(), token.Subject);
    }

    [Fact]
    public async Task An_app_switched_off_for_a_person_asks_first_and_then_tells_the_app()
    {
        await using var host = await IssuerHost.StartAsync();
        await OwnerPostsAsync(host, $"/persons/{OldInstall.MemberId}", ("do", "app"), ("app", OldInstall.AppId.ToString()), ("default", "member"));
        Assert.Empty(await ToldAsync(host));          // the switch only leads to the question

        await OwnerPostsAsync(host, $"/persons/{OldInstall.MemberId}/apps/{OldInstall.AppId}/off");
        var (url, token) = Assert.Single(await ToldAsync(host));
        Assert.Equal(OldInstall.AppBackchannel, url);
        Assert.True(Ended(token));
    }

    [Fact]
    public async Task A_block_tells_every_connected_app()
    {
        await using var host = await IssuerHost.StartAsync();
        await OtherAppAsync(host);
        await OwnerPostsAsync(host, $"/people/{OldInstall.MemberId}/block");
        var told = await EndedAsync(host);
        Assert.Equal([OldInstall.AppBackchannel, OtherBackchannel], told.Select(t => t.Url).Order().ToArray());
        Assert.All(told, t => Assert.Equal(OldInstall.MemberSub.ToString(), t.Token.Subject));
    }

    [Fact]
    public async Task A_delete_tells_every_connected_app()
    {
        await using var host = await IssuerHost.StartAsync();
        await OtherAppAsync(host);
        await OwnerPostsAsync(host, $"/people/{OldInstall.MemberId}/delete");
        Assert.Equal(0, await host.CountAsync("select count(*) from users where id = $1", OldInstall.MemberId));
        var told = await EndedAsync(host);
        Assert.Equal([OldInstall.AppBackchannel, OtherBackchannel], told.Select(t => t.Url).Order().ToArray());
        Assert.All(told, t => Assert.Equal(OldInstall.MemberSub.ToString(), t.Token.Subject));
    }

    [Fact]
    public async Task An_ordinary_end_of_a_session_never_says_that_the_access_ended()
    {
        await using var host = await IssuerHost.StartAsync();

        // signed out by the app's own door
        var session = await host.SessionOfAsync(OldInstall.MemberId);
        var tokens = await host.SignInAsync(session);
        using (var signedOut = await host.GetAsync($"/oidc/end-session?id_token_hint={Uri.EscapeDataString(tokens.IdToken)}&client_id={OldInstall.AppClientId}", session)) Assert.Equal(HttpStatusCode.OK, signedOut.StatusCode);
        Assert.Single(await ToldAsync(host));

        // the account is switched
        var switched = await host.SessionOfAsync(OldInstall.MemberId);
        await host.SignInAsync(switched);
        var session2 = await host.Data.ScalarAsync<Guid>("select session_id from oidc_grants", CancellationToken.None);
        await host.Kit.App.Services.GetRequiredService<IssuerFlow>().LeaveAsync(session2, "AAAAAAAAAAAAAAAAAAAAAA", host.Clock.GetUtcNow());
        host.Clock.Advance(TimeSpan.FromMinutes(1));
        await host.DeliverAsync();

        // a new password ends the other sessions
        await host.SignInAsync(await host.SessionOfAsync(OldInstall.MemberId));
        var (status, html, _) = await PostAsync(host, await host.SessionOfAsync(OldInstall.MemberId), "/account/password", ("current", OldInstall.MemberPassword), ("next", "another-throwaway-password-9"));
        Assert.True(status == HttpStatusCode.SeeOther, $"{status} {html}");

        // a session that just ends (a removed device, an expired one)
        await host.SignInAsync(await host.SessionOfAsync(OldInstall.MemberId));
        await host.Data.ExecAsync("delete from sessions where user_id = $1", CancellationToken.None, OldInstall.MemberId);

        var all = await ToldAsync(host);
        Assert.True(all.Count >= 4, all.Count.ToString());
        Assert.DoesNotContain(all, t => Ended(t.Token));
    }

    [Fact]
    public async Task Another_role_or_the_role_given_back_says_nothing_about_the_access()
    {
        await using var host = await IssuerHost.StartAsync();
        var role = await host.Data.ScalarAsync<string>("select role from oidc_roles where app_id = $1 and user_id = $2", CancellationToken.None, OldInstall.AppId, OldInstall.MemberId);
        var other = await host.Data.ScalarAsync<string>("select r from oidc_apps a, unnest(a.roles) r where a.id = $1 and r <> $2 limit 1", CancellationToken.None, OldInstall.AppId, role);
        await OwnerPostsAsync(host, $"/centre/apps/{OldInstall.AppId}/roles/{OldInstall.MemberId}", ("role", other!));
        Assert.Empty(await EndedAsync(host));
    }

    [Fact]
    public async Task An_end_of_access_that_an_app_does_not_take_is_not_given_up_without_a_notice_to_the_owner()
    {
        await using var host = await IssuerHost.StartAsync();
        host.AppAnswer = () => new HttpResponseMessage(HttpStatusCode.InternalServerError);
        await TakeRoleAsync(host);
        for (var i = 0; i < 4; i++) { await host.DeliverAsync(); host.Clock.Advance(TimeSpan.FromMinutes(31)); }
        Assert.Equal(0, await host.CountAsync("select count(*) from notifications where kind = 'access-ended'"));
        await host.DeliverAsync();
        Assert.Equal(1, await host.CountAsync("select count(*) from oidc_logouts where access_ended and done_at is not null and result <> 'ok'"));
        Assert.Equal(1, await host.CountAsync("select count(*) from notifications where kind = 'access-ended' and user_id = $1 and body like '%test-member%'", OldInstall.OwnerId));
    }
}
