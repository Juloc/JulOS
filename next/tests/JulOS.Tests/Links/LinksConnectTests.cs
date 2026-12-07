using System.Net;
using System.Text.Json;
using JulOS.Tests.Import;

namespace JulOS.Tests.Links;

/// <summary>
/// An app connects itself to the new JulOS on the consent page (docs/ON-BASE.md step 4, S1): the answer carries the sign-in client and the key at the AI app, the person signs in through the client, and the unlink takes it all away again.
/// </summary>
public class LinksConnectTests
{
    private static string Str(JsonElement e, params string[] path) { foreach (var p in path) e = e.GetProperty(p); return e.GetString()!; }

    [Fact]
    public async Task A_consent_with_sign_in_gives_the_app_its_client_and_the_person_signs_in_through_it()
    {
        await using var h = await LinksHost.StartAsync();
        var answer = await h.ConnectAsync("signin,tools");
        Assert.Equal(OldInstall.IssuerAddress, Str(answer, "signin", "issuer"));
        var clientId = Str(answer, "signin", "clientId");
        var secret = Str(answer, "signin", "clientSecret");
        Assert.False(answer.TryGetProperty("ai", out _));
        Assert.Equal(1, await h.CountAsync("select count(*) from app_links where origin = $1 and oidc_app_id is not null", LinksHost.TodoOrigin));

        // the owner is admin in every app: authorize, exchange at the token door with the secret the answer gave
        var to = await h.Centre.VisitAsync(h.Centre.AuthorizeUrl(redirect: LinksHost.TodoCallback, clientId: clientId), h.Owner);
        Assert.StartsWith(LinksHost.TodoCallback + "?", to);
        using var token = await h.Centre.TokenAsync(IssuerHostCode(to), redirect: LinksHost.TodoCallback, secret: secret, clientId: clientId);
        Assert.Equal(HttpStatusCode.OK, token.StatusCode);
    }

    private static string IssuerHostCode(string to) => Hub.IssuerHost.Query(to)["code"];

    [Fact]
    public async Task The_unlink_blocks_the_client_the_old_secret_is_dead_and_the_app_is_told_by_a_logout_token()
    {
        await using var h = await LinksHost.StartAsync();
        var answer = await h.ConnectAsync("signin,tools");
        var clientId = Str(answer, "signin", "clientId");
        var secret = Str(answer, "signin", "clientSecret");
        var ownerSession = h.Owner;
        var to = await h.Centre.VisitAsync(h.Centre.AuthorizeUrl(redirect: LinksHost.TodoCallback, clientId: clientId), ownerSession);
        using (var token = await h.Centre.TokenAsync(IssuerHostCode(to), redirect: LinksHost.TodoCallback, secret: secret, clientId: clientId)) Assert.Equal(HttpStatusCode.OK, token.StatusCode);

        Assert.Equal(HttpStatusCode.NoContent, await h.UnlinkAsync(await KeyOfAsync(h, answer)));
        Assert.False(await h.ScalarAsync<bool>("select enabled from oidc_apps where client_id = $1", clientId));
        // the app is told that its sessions ended, and nobody can sign in through it any more
        Assert.Equal(1, await h.Centre.DeliverAsync());
        Assert.Single(h.Centre.Posted);
        Assert.StartsWith(LinksHost.TodoBackchannel, h.Centre.Posted[0].Url.ToString());
        // the client is out of service: the authorize door does not send the person back to the app with a code any more
        using var again = await h.Centre.GetAsync(h.Centre.AuthorizeUrl(redirect: LinksHost.TodoCallback, clientId: clientId), ownerSession);
        var text = await again.Content.ReadAsStringAsync();
        Assert.DoesNotContain(LinksHost.TodoCallback + "?code=", text);
        Assert.DoesNotContain("code=", again.Headers.Location?.OriginalString ?? "");
    }

    /// <summary>The key of the connect: the exchange gives it in <c>key</c>.</summary>
    private static Task<string> KeyOfAsync(LinksHost h, JsonElement answer) => Task.FromResult(Str(answer, "key"));

    [Fact]
    public async Task A_reconnect_renews_the_secret_and_keeps_one_client()
    {
        await using var h = await LinksHost.StartAsync();
        var first = await h.ConnectAsync("signin,tools");
        var second = await h.ConnectAsync("signin,tools");
        Assert.Equal(Str(first, "signin", "clientId"), Str(second, "signin", "clientId"));
        Assert.NotEqual(Str(first, "signin", "clientSecret"), Str(second, "signin", "clientSecret"));
        Assert.Equal(1, await h.CountAsync("select count(*) from oidc_apps where client_id = $1", Str(first, "signin", "clientId")));
        Assert.Equal(2L, await h.ScalarAsync<long>("select generation from app_links"));
    }

    [Fact]
    public async Task A_member_who_is_an_administrator_may_connect_tools_but_not_let_an_app_sign_people_in()
    {
        await using var h = await LinksHost.StartAsync();
        // the member of the made-up install is no owner (decision 18): the page lets them tick tools only, and a try with sign-in does not end in a code
        var p = LinksHost.Pkce.New();
        var (_, code) = await h.AllowAsync(LinksHost.ConnectUrl(p, "signin,tools"), h.Member, OldInstall.MemberId, "signin", "tools");
        Assert.Null(code);
        Assert.Equal(0, await h.CountAsync("select count(*) from app_links"));
    }

    [Fact]
    public async Task An_app_with_the_ai_right_gets_an_entry_at_the_ai_app_and_the_unlink_removes_it()
    {
        await using var h = await LinksHost.StartAsync();
        var answer = await h.ConnectAsync("signin,tools,ai");
        Assert.Equal(FakeAi.Address, Str(answer, "ai", "base"));
        Assert.StartsWith("cak_", Str(answer, "ai", "key"));
        Assert.Single(h.Ai.Entries);

        Assert.Equal(HttpStatusCode.NoContent, await h.UnlinkAsync(Str(answer, "key")));
        Assert.Empty(h.Ai.Entries);
    }

    [Fact]
    public async Task When_the_ai_app_does_not_answer_the_unlink_still_ends_the_link_and_the_entry_waits_for_the_hourly_retry()
    {
        await using var h = await LinksHost.StartAsync();
        var answer = await h.ConnectAsync("signin,ai");
        h.Ai.FailDelete = true;
        Assert.Equal(HttpStatusCode.NoContent, await h.UnlinkAsync(Str(answer, "key")));
        Assert.Equal(1, await h.CountAsync("select count(*) from ai_entries_pending"));
        Assert.Single(h.Ai.Entries);
    }

    [Fact]
    public async Task Without_a_connected_ai_app_a_consent_with_the_ai_right_does_not_end_in_a_key()
    {
        await using var h = await LinksHost.StartAsync();
        h.Ai.Connected = false;
        var p = LinksHost.Pkce.New();
        var (allowed, code) = await h.AllowAsync(LinksHost.ConnectUrl(p, "signin,ai"), h.Owner, OldInstall.OwnerId, "signin", "ai");
        if (code is not null)
        {
            var (status, _) = await h.ExchangeAsync(code, p);
            Assert.NotEqual(HttpStatusCode.OK, status);
        }
        else Assert.NotEqual(HttpStatusCode.Found, allowed.Status);
        Assert.Equal(0, await h.CountAsync("select count(*) from app_links"));
        Assert.Empty(h.Ai.Entries);
    }
}
