using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using Base.Service;
using Base.Web;
using JulOS.Hub;
using JulOS.Tests.Import;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Hub;

/// <summary>
/// The sign-in centre against the real client of the base: a second JulOS host (the base's "sign in through the hub", AUTH-13) is an app of the centre. It begins the flow, the person signs in at the centre, the app exchanges the code at the token door, checks the ID token
/// against the keys the centre publishes and makes the person; when the session at the centre ends, the app is told by the logout token and ends its own session. Nothing is faked on either side but the network: each host reaches the other through its test server.
/// </summary>
public class IssuerHubClientTests
{
    internal const string RpAddress = "https://rp.example.com", RpClientId = "abcdefabcdefabcdefabcdefabcdefab", RpSecret = "rp-secret-throwaway-1";

    internal sealed class World : IAsyncDisposable
    {
        public required IssuerHost Centre;
        public required AppKit Rp;
        public required HttpMessageInvoker ToCentre;
        /// <summary>How often a sign-in of this browser went through the continue door (a person the app did not know yet).</summary>
        public int Continued;

        public static async Task<World> CreateAsync()
        {
            var centre = await IssuerHost.StartAsync();
            // the app is registered at the centre the way an administrator would (the pages for that come with the next step): its two addresses, both ways of a role
            await centre.Data.ExecAsync(
                "insert into oidc_apps (id, name, client_id, secret_hash, redirect_uris, post_logout_uris, backchannel_uri, roles, enabled, created_at, secret_changed_at, backchannel_private) values ($1, 'Satellite', $2, $3, $4, '{}', $5, $6, true, now(), now(), false)",
                CancellationToken.None, Guid.NewGuid(), RpClientId, IssuerRules.Hash(RpSecret), new[] { RpAddress + HubPaths.Callback }, RpAddress + HubPaths.BackChannelLogout, new[] { "admin", "member" });
            var appId = await centre.Data.ScalarAsync<Guid>("select id from oidc_apps where client_id = $1", CancellationToken.None, RpClientId);
            await centre.Data.ExecAsync("insert into oidc_roles (app_id, user_id, role) values ($1, $2, 'member')", CancellationToken.None, appId, OldInstall.MemberId);

            var toCentre = new HttpMessageInvoker(centre.Kit.App.GetTestServer().CreateHandler());
            var rp = await AppKit.StartAsync(background: false, baseAddress: RpAddress, afterBase: services =>
            {
                services.Remove(services.Single(d => d.ServiceType == typeof(HubDirectory)));
                services.AddSingleton(sp => new HubDirectory(sp.GetRequiredService<TimeProvider>(), new Handler(toCentre)));
            });
            await rp.AddPersonAsync("rp-root", "admin");          // the app has its own administrator; the people of the centre come in beside them
            var store = rp.App.Services.GetRequiredService<HubSettingsStore>();
            await store.SaveAsync(OldInstall.IssuerAddress, RpClientId, RpSecret, enabled: true);
            rp.App.Services.GetRequiredService<HubDirectory>().Forget();

            var world = new World { Centre = centre, Rp = rp, ToCentre = toCentre };
            var toRp = new HttpMessageInvoker(rp.App.GetTestServer().CreateHandler());
            centre.Forward = request => toRp.SendAsync(request, CancellationToken.None).ContinueWith(t => t.Result);
            return world;
        }

        private sealed class Handler(HttpMessageInvoker inner) : HttpMessageHandler
        {
            protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => inner.SendAsync(request, ct);
        }

        /// <summary>The browser: begin at the app, go to the centre with the cookie of a person's session there, come back to the app with the code, and go on as the app says (<see cref="HubAnswer"/>). Gives the answer of the app's callback.</summary>
        public async Task<(HttpResponseMessage Callback, string? RpSession)> SignInAsync(string centreSession)
        {
            using var begin = new HttpRequestMessage(HttpMethod.Post, HubPaths.Begin) { Content = new FormUrlEncodedContent([]) };
            begin.Headers.Add("Origin", RpAddress);
            begin.Headers.Add("Sec-Fetch-Site", "same-origin");
            using var begun = await Rp.Client.SendAsync(begin);
            Assert.Equal(HttpStatusCode.OK, begun.StatusCode);
            var flowCookie = begun.Headers.GetValues("Set-Cookie").Select(c => c.Split(';')[0]).Single(c => c.Contains("hubflow"));
            var authorize = IssuerHost.Target(await begun.Content.ReadAsStringAsync());
            Assert.StartsWith(OldInstall.IssuerAddress + "/oidc/authorize?", authorize);

            var back = await Centre.VisitAsync(new Uri(authorize).PathAndQuery, centreSession);
            Assert.StartsWith(RpAddress + HubPaths.Callback + "?", back);

            using var callback = new HttpRequestMessage(HttpMethod.Get, new Uri(back).PathAndQuery);
            callback.Headers.Add("Cookie", flowCookie);
            var answer = await Rp.Client.SendAsync(callback);
            var (session, continued) = await HubAnswer.FinishAsync(Rp.Client, JulOSHost.AppIdValue, answer, flowCookie);
            if (continued) Continued++;
            return (answer, session?.Split('=', 2)[1]);
        }

        public async Task<bool> RpAliveAsync(string session)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/account");
            request.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: true) + "=" + session);
            using var response = await Rp.Client.SendAsync(request);
            return response.StatusCode == HttpStatusCode.OK;
        }

        public async ValueTask DisposeAsync() { await Rp.DisposeAsync(); await Centre.DisposeAsync(); }
    }

    [Fact]
    public async Task The_administrator_of_the_old_centre_signs_in_to_an_app_through_it_as_the_same_person_with_the_admin_role()
    {
        await using var w = await World.CreateAsync();
        var (callback, session) = await w.SignInAsync(await w.Centre.SessionOfAsync(OldInstall.OwnerId));
        Assert.Equal(HttpStatusCode.OK, callback.StatusCode);
        Assert.NotNull(session);
        Assert.True(await w.RpAliveAsync(session!));

        // the app made a person from what the centre said: the name, the role, and the sub the old centre gave
        Assert.Equal("admin", await w.Rp.Data.ScalarAsync<string>("select roles[1] from users where name = 'test-owner'", CancellationToken.None));
        Assert.Equal(OldInstall.OwnerSub.ToString(), await w.Rp.Data.ScalarAsync<string>("select hub_sub from users where name = 'test-owner'", CancellationToken.None));
    }

    [Fact]
    public async Task A_person_who_signed_in_once_gets_in_the_next_time_at_once()
    {
        await using var w = await World.CreateAsync();
        var centreSession = await w.Centre.SessionOfAsync(OldInstall.MemberId);
        var (_, first) = await w.SignInAsync(centreSession);
        Assert.NotNull(first);
        Assert.Equal(1, w.Continued);
        var people = await w.Rp.Data.ScalarAsync<long>("select count(*) from users", CancellationToken.None);

        var (callback, second) = await w.SignInAsync(centreSession);
        Assert.Equal(HttpStatusCode.OK, callback.StatusCode);
        Assert.NotNull(second);
        Assert.Equal(1, w.Continued);          // the session came with the callback itself
        Assert.True(await w.RpAliveAsync(second!));
        Assert.Equal(people, await w.Rp.Data.ScalarAsync<long>("select count(*) from users", CancellationToken.None));
    }

    [Fact]
    public async Task A_member_with_the_role_member_in_the_app_signs_in_and_a_person_without_a_role_there_does_not()
    {
        await using var w = await World.CreateAsync();
        var (_, member) = await w.SignInAsync(await w.Centre.SessionOfAsync(OldInstall.MemberId));
        Assert.NotNull(member);
        Assert.Equal("member", await w.Rp.Data.ScalarAsync<string>("select roles[1] from users where name = 'test-member'", CancellationToken.None));

        // the guest has a role only in another app: the centre says "no access" and the app is never asked
        var to = await w.Centre.VisitAsync(w.Centre.AuthorizeUrl(clientId: RpClientId, redirect: RpAddress + HubPaths.Callback), await w.Centre.SessionOfAsync(OldInstall.GuestId));
        Assert.StartsWith("/oidc/no-access", to);
    }

    [Fact]
    public async Task When_the_session_at_the_centre_ends_the_app_is_told_by_the_logout_token_and_ends_its_own_session()
    {
        await using var w = await World.CreateAsync();
        var centreSession = await w.Centre.SessionOfAsync(OldInstall.OwnerId);
        var (_, session) = await w.SignInAsync(centreSession);
        Assert.True(await w.RpAliveAsync(session!));

        await w.Centre.Data.ExecAsync("delete from sessions where user_id = $1", CancellationToken.None, OldInstall.OwnerId);          // signed out at the centre, by any way
        Assert.Equal(1, await w.Centre.DeliverAsync());
        Assert.Equal(1, await w.Centre.CountAsync("select count(*) from oidc_logouts where done_at is not null and result = 'ok'"));      // the app took the token: it checked the signature against the published keys
        Assert.False(await w.RpAliveAsync(session!));
    }

    [Fact]
    public async Task What_the_person_sets_at_the_centre_counts_in_the_app_at_sign_in_and_at_once_on_a_change()
    {
        await using var w = await World.CreateAsync();
        const string Set = "insert into user_settings (user_id, key, value) values ($1, $2, to_jsonb($3::text)) on conflict (user_id, key) do update set value = excluded.value";
        Task AtCentreAsync(string key, string value) => w.Centre.Data.ExecAsync(Set, CancellationToken.None, OldInstall.MemberId, key, value);
        await AtCentreAsync("lang", "en");
        await AtCentreAsync("scheme", "dark");
        var (_, session) = await w.SignInAsync(await w.Centre.SessionOfAsync(OldInstall.MemberId));

        async Task<string> RpPageAsync()
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, "/account");
            request.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: true) + "=" + session);
            using var response = await w.Rp.Client.SendAsync(request);
            return Regex.Match(await response.Content.ReadAsStringAsync(), "<html[^>]*>").Value;
        }
        var atSignIn = await RpPageAsync();
        Assert.Contains("lang=\"en\"", atSignIn);
        Assert.Contains("data-scheme=\"dark\"", atSignIn);

        await AtCentreAsync("lang", "de");
        Assert.Equal(1, await w.Centre.DeliverAsync());
        Assert.Equal(1, await w.Centre.CountAsync("select count(*) from oidc_logouts where reason = 'settings' and result = 'ok'"));      // the app took it
        Assert.Contains("lang=\"de\"", await RpPageAsync());
        Assert.True(await w.RpAliveAsync(session!));          // and nobody was signed out

        await w.Centre.Data.ExecAsync("delete from user_settings where user_id = $1", CancellationToken.None, OldInstall.MemberId);
        await w.Centre.DeliverAsync();
        Assert.DoesNotContain("data-scheme", await RpPageAsync());
        Assert.Equal(0, await w.Rp.Data.ScalarAsync<long>("select count(*) from hub_settings", CancellationToken.None));
    }

    /// <summary>The centre signs a statement for one call (<see cref="ToolSigner"/>, the signing of the door of statements).</summary>
    private static async Task<string> SignStatementAsync(IssuerHost centre, Guid sub, string tool, string args, ToolMode mode = ToolMode.Read, string audience = RpAddress)
    {
        var signer = centre.Kit.App.Services.GetRequiredService<ToolSigner>();
        var request = new ToolStatementRequest(sub, audience, "ai", "claude-code", "Claude Code", tool, args, mode);
        Assert.Null(signer.Check(request));
        var result = await signer.SignAsync(request, CancellationToken.None);
        Assert.True(result.Ok, result.Error?.Code);
        return result.Value.Jwt;
    }

    private static string Fingerprint(string canonical) => Convert.ToBase64String(System.Security.Cryptography.SHA256.HashData(System.Text.Encoding.UTF8.GetBytes(canonical))).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    [Fact]
    public async Task A_statement_the_centre_signs_for_a_call_is_accepted_by_the_tool_door_of_the_base_and_nothing_else_is()
    {
        await using var w = await World.CreateAsync();
        var (_, session) = await w.SignInAsync(await w.Centre.SessionOfAsync(OldInstall.MemberId));          // the app now knows the person by the sub the centre gave
        Assert.NotNull(session);
        // the AI app of the family is connected to the app: its key (scope tools), its client id for azp, the address the statements are for
        var key = ConnectRules.NewKey();
        await w.Rp.Data.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, 'https://ai.example.com', 'The AI app', 'https://ai.example.com/connect/back', $2, $3, now(), 'ai', $4)",
            CancellationToken.None, Guid.NewGuid(), new[] { "tools" }, ConnectRules.Hash(key), RpAddress);
        var args = Fingerprint("{}");

        async Task<HttpResponseMessage> CallAsync(string? statement)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/mcp/v1") { Content = new StringContent("""{"jsonrpc":"2.0","id":1,"method":"tools/list"}""", System.Text.Encoding.UTF8, "application/json") };
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + key);
            if (statement is not null) request.Headers.TryAddWithoutValidation("X-Hub-Statement", statement);
            return await w.Rp.Client.SendAsync(request);
        }

        var good = await SignStatementAsync(w.Centre, OldInstall.MemberSub, "tools/list", args);
        using (var ok = await CallAsync(good)) Assert.Equal(HttpStatusCode.OK, ok.StatusCode);
        using (var replay = await CallAsync(good)) Assert.Equal(HttpStatusCode.Unauthorized, replay.StatusCode);                                  // a statement is used once
        using (var none = await CallAsync(null)) Assert.Equal(HttpStatusCode.Unauthorized, none.StatusCode);                                     // the key is no person by itself
        using (var audience = await CallAsync(await SignStatementAsync(w.Centre, OldInstall.MemberSub, "tools/list", args, audience: "https://other.example.com"))) Assert.Equal(HttpStatusCode.Unauthorized, audience.StatusCode);
        using (var other = await CallAsync(await SignStatementAsync(w.Centre, OldInstall.MemberSub, "tools/list", Fingerprint("{\"x\":1}")))) Assert.Equal(HttpStatusCode.Unauthorized, other.StatusCode);          // not the arguments of this call
        var chars = (await SignStatementAsync(w.Centre, OldInstall.MemberSub, "tools/list", args)).ToCharArray();
        chars[^3] = chars[^3] == 'A' ? 'B' : 'A';
        using (var forged = await CallAsync(new string(chars))) Assert.Equal(HttpStatusCode.Unauthorized, forged.StatusCode);                   // a changed signature
        // a person the app does not know
        using (var stranger = await CallAsync(await SignStatementAsync(w.Centre, Guid.NewGuid(), "tools/list", args))) Assert.Equal(HttpStatusCode.NotFound, stranger.StatusCode);
    }

    [Fact]
    public async Task The_centre_never_signs_what_the_reader_would_refuse()
    {
        await using var w = await World.CreateAsync();
        var signer = w.Centre.Kit.App.Services.GetRequiredService<ToolSigner>();
        var good = new ToolStatementRequest(OldInstall.MemberSub, RpAddress, "ai", "claude-code", "Claude Code", "save_item", Fingerprint("{}"), ToolMode.Approved);
        Assert.Null(signer.Check(good));
        Assert.Null(signer.Check(good with { Card = true }));          // via card only on an approved statement
        foreach (var bad in new[] { good with { Mode = ToolMode.Read, Card = true }, good with { Mode = ToolMode.Chat, Card = true }, good with { Args = "short" }, good with { Tool = "has space" }, good with { Audience = "http://insecure.example.com" }, good with { Sub = Guid.Empty }, good with { Mode = (ToolMode)9 } })
            Assert.NotNull(signer.Check(bad));
    }
}
