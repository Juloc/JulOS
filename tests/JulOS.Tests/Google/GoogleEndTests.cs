using System.Diagnostics;
using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using Base.Service;
using JulOS.Google;
using JulOS.Hub;
using JulOS.Tests.Import;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;

namespace JulOS.Tests.Google;

/// <summary>
/// "Google ganz trennen" (decision 146, <c>/settings/google/disconnect</c>): the apps are asked side by side and named, one press revokes at all of them, the order is a token that holds for its app alone, once and two minutes, an app
/// that does not answer holds nobody up, and it is only ever about the person's own grant. Every app is a stand-in in this process.
/// </summary>
public partial class GoogleEndTests
{
    [GeneratedRegex("<form[^>]*action=\"/settings/google/disconnect\"[^>]*>.*?</form>", RegexOptions.Singleline)] private static partial Regex EndForm();
    [GeneratedRegex("<(?:input|button)[^>]*name=\"([^\"]*)\"[^>]*value=\"([^\"]*)\"")] private static partial Regex Field();

    private const string Grant = GooglePaths.AppGrantPath;

    private sealed class World : IAsyncDisposable
    {
        public GoogleWorld Base = null!;
        public FakeGrantApps Apps = null!;
        public Guid OwnerSub, MemberSub;

        public static async Task<World> StartAsync()
        {
            var w = new World { Base = await GoogleWorld.StartAsync() };
            await w.Base.LinkSignInAsync(w.Base.TodoId, GoogleWorld.Todo, "todo-client");
            await w.Base.LinkSignInAsync(w.Base.NotesId, GoogleWorld.Notes, "notes-client");
            await w.Base.LinkSignInAsync(w.Base.ThirdId, GoogleWorld.Third, "third-client");
            w.OwnerSub = await w.Base.SubAsync(OldInstall.OwnerId);
            w.MemberSub = await w.Base.SubAsync(OldInstall.MemberId);
            w.Apps = w.Base.Apps();
            return w;
        }

        public Task<Links.LinksHost.R> VisitAsync(string? session = null) => Base.Host.GetAsync(GoogleEndPage.Address, session ?? Base.Host.Owner);

        public Task<Links.LinksHost.R> PressAsync(string page, params (string, string)[] more) => PressAsAsync(Base.Host.Owner, null, page, more);

        public Task<Links.LinksHost.R> PressAsAsync(string session, Guid? person, string page, params (string, string)[] more)
        {
            var form = EndForm().Match(page);
            Assert.True(form.Success, "no button that ends the access");
            var fields = Field().Matches(form.Value).Select(m => (WebUtility.HtmlDecode(m.Groups[1].Value), WebUtility.HtmlDecode(m.Groups[2].Value))).ToArray();
            return Base.Host.PostAsync(GoogleEndPage.Address, session, person, [.. fields, .. more]);
        }

        /// <summary>The row of an app in an answer of the page.</summary>
        public static string Row(string html, string name) => html.Split("<li>").Single(s => s.Contains(">" + name + "<"));

        public ValueTask DisposeAsync() => Base.DisposeAsync();
    }

    [Fact]
    public async Task The_visit_asks_every_linked_app_with_the_right_for_status_and_names_who_loses_Google_and_who_is_not_reached()
    {
        await using var w = await World.StartAsync();
        w.Apps.Says(GoogleWorld.Notes, """{"connected":false}""");
        var both = await w.VisitAsync();
        Assert.Equal(HttpStatusCode.OK, both.Status);
        Assert.Contains("Loses Google", World.Row(both.Html, "Todo"));
        Assert.Contains("Not connected", World.Row(both.Html, "Notes"));
        Assert.DoesNotContain("third.example.com", both.Html);          // no right: not asked and not named
        Assert.Equal([GoogleWorld.Notes + Grant, GoogleWorld.Todo + Grant], w.Apps.Calls.Select(c => c.Url.ToString()).Order());
        Assert.All(w.Apps.Calls, c => Assert.Equal(("POST", "application/x-www-form-urlencoded", "status"), (c.Method, c.ContentType, c.Action)));

        w.Apps.Fails(GoogleWorld.Notes);
        var one = await w.VisitAsync();
        Assert.Contains("Not reached", World.Row(one.Html, "Notes"));
        Assert.Contains("Loses Google", World.Row(one.Html, "Todo"));

        // nothing connected anywhere: no button
        w.Apps.Says(GoogleWorld.Notes, """{"connected":false}""");
        w.Apps.Says(GoogleWorld.Todo, """{"connected":false}""");
        var none = await w.VisitAsync();
        Assert.Contains("There is nothing to disconnect", none.Html);
        Assert.DoesNotMatch(EndForm(), none.Html);
    }

    [Fact]
    public async Task One_press_sends_revoke_to_all_of_them_and_shows_the_result_per_app()
    {
        await using var w = await World.StartAsync();
        var page = await w.VisitAsync();
        w.Apps.Calls.Clear();
        w.Apps.Says(GoogleWorld.Notes, """{"revoked":false}""");
        var done = await w.PressAsync(page.Html);
        Assert.Equal(HttpStatusCode.OK, done.Status);
        Assert.DoesNotContain("id=\"really-form\"", done.Html);          // the button was the one confirmation
        Assert.Contains("Disconnected", World.Row(done.Html, "Todo"));
        Assert.Contains("Nothing to disconnect", World.Row(done.Html, "Notes"));
        Assert.Equal([GoogleWorld.Notes + Grant, GoogleWorld.Todo + Grant], w.Apps.Calls.Select(c => c.Url.ToString()).Order());
        Assert.All(w.Apps.Calls, c => Assert.Equal("revoke", c.Action));
        Assert.Equal(1, await w.Base.Host.CountAsync("select count(*) from account_audit where event = 'google.ended' and detail like '%https://todo.example.com=revoked%'"));

        w.Apps.Fails(GoogleWorld.Todo);
        var half = await w.PressAsync(page.Html);
        Assert.Contains("Not reached", World.Row(half.Html, "Todo"));
    }

    [Fact]
    public async Task A_post_that_no_press_confirmed_sends_nothing()
    {
        await using var w = await World.StartAsync();
        var answer = await w.Base.Host.PostAsync(GoogleEndPage.Address, w.Base.Host.Owner, null);
        Assert.Contains("id=\"really-form\"", answer.Html);
        Assert.DoesNotContain(w.Apps.Calls, c => c.Action == "revoke");
    }

    [Fact]
    public async Task The_token_holds_only_for_its_app_once_and_two_minutes()
    {
        await using var w = await World.StartAsync();
        var page = await w.VisitAsync();
        await w.PressAsync(page.Html);
        var calls = w.Apps.Calls.ToList();
        Assert.Equal(4, calls.Count(c => c.Token.Length > 0));
        var keys = new JsonWebKeySet(await w.Base.Host.Centre.Client.GetStringAsync(IssuerPaths.Jwks)).GetSigningKeys();
        var clients = new Dictionary<string, string> { [GoogleWorld.Todo] = "todo-client", [GoogleWorld.Notes] = "notes-client" };
        foreach (var call in calls)
        {
            var jwt = call.Jwt;
            Assert.Equal((IssuerTokens.GoogleGrantType, "ES256"), (jwt.Typ, jwt.Alg));
            using var payload = JsonDocument.Parse(Base64UrlEncoder.DecodeBytes(jwt.EncodedPayload));
            Assert.Equal(["action", "aud", "exp", "iat", "iss", "jti", "sub"], payload.RootElement.EnumerateObject().Select(p => p.Name).Order());
            Assert.Equal(GoogleWorld.Hub, jwt.Issuer);
            Assert.Equal([clients[call.Origin]], jwt.Audiences);
            Assert.Equal(w.OwnerSub.ToString(), jwt.Subject);
            Assert.InRange(payload.RootElement.GetProperty("exp").GetInt64() - payload.RootElement.GetProperty("iat").GetInt64(), 1, 120);

            // as an app checks it: its own client id holds, another app's does not, and after two minutes (and the minute an app allows for clocks) none does
            var now = w.Base.Host.Centre.Clock.GetUtcNow();
            async Task<bool> Holds(string audience, TimeSpan later) => (await new JsonWebTokenHandler().ValidateTokenAsync(call.Token, new TokenValidationParameters
            {
                ValidIssuer = GoogleWorld.Hub, ValidAudience = audience, IssuerSigningKeys = keys, ValidAlgorithms = [SecurityAlgorithms.EcdsaSha256], RequireExpirationTime = true,
                LifetimeValidator = (_, expires, _, _) => expires > (now + later - TimeSpan.FromSeconds(60)).UtcDateTime,
            })).IsValid;
            Assert.True(await Holds(clients[call.Origin], TimeSpan.Zero));
            Assert.False(await Holds(clients.Values.Single(v => v != clients[call.Origin]), TimeSpan.Zero));
            Assert.False(await Holds(clients[call.Origin], TimeSpan.FromMinutes(3.1)));

            // it is nothing else: no sign-out hint, no access token
            Assert.Null(await IssuerTokens.ReadHintAsync(call.Token, GoogleWorld.Hub, keys));
            Assert.Null(await IssuerTokens.ReadAccessTokenAsync(call.Token, GoogleWorld.Hub, keys));
        }
        Assert.Equal(calls.Count, calls.Select(c => c.Jwt.Id).Distinct().Count());          // one use each: a new jti for every call
    }

    [Fact]
    public async Task An_app_that_hangs_does_not_hold_up_the_others()
    {
        await using var w = await World.StartAsync();
        var caller = w.Base.Host.Centre.Kit.App.Services.GetRequiredService<GoogleGrantCaller>();
        caller.Timeout = caller.RevokeTimeout = TimeSpan.FromSeconds(2);
        w.Apps.Hangs(GoogleWorld.Notes);          // first in the order of names
        var time = Stopwatch.StartNew();
        var page = await w.VisitAsync();
        Assert.InRange(time.Elapsed, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(12));
        Assert.Contains("Not reached", World.Row(page.Html, "Notes"));
        Assert.Contains("Loses Google", World.Row(page.Html, "Todo"));
        var calls = w.Apps.Calls.ToDictionary(c => c.Origin, c => c.At);
        Assert.True((calls[GoogleWorld.Todo] - calls[GoogleWorld.Notes]).Duration() < TimeSpan.FromSeconds(1.5), "the second app waited for the first");

        time.Restart();
        var done = await w.PressAsync(page.Html);
        Assert.InRange(time.Elapsed, TimeSpan.FromSeconds(1.5), TimeSpan.FromSeconds(12));
        Assert.Contains("Disconnected", World.Row(done.Html, "Todo"));
        Assert.Contains("Not reached", World.Row(done.Html, "Notes"));
    }

    [Theory]
    [InlineData(HttpStatusCode.Found, "")]
    [InlineData(HttpStatusCode.BadRequest, """{"connected":true}""")]
    [InlineData(HttpStatusCode.OK, "not json")]
    [InlineData(HttpStatusCode.OK, """{"connected":"yes"}""")]
    [InlineData(HttpStatusCode.OK, """[true]""")]
    [InlineData(HttpStatusCode.OK, "long")]
    public async Task A_redirect_a_refusal_or_a_wrong_or_long_answer_is_not_reached(HttpStatusCode status, string body)
    {
        await using var w = await World.StartAsync();
        w.Apps.Says(GoogleWorld.Todo, body == "long" ? "{\"connected\":true,\"x\":\"" + new string('a', GooglePaths.GrantAnswerCap) + "\"}" : body, status);
        var page = await w.VisitAsync();
        Assert.Contains("Not reached", World.Row(page.Html, "Todo"));
        Assert.Equal(1, w.Apps.Calls.Count(c => c.Origin == GoogleWorld.Todo));          // nothing followed
    }

    [Fact]
    public async Task An_app_is_called_only_at_its_registered_origin_under_the_network_policy_of_the_logout_token()
    {
        await using var w = await World.StartAsync();
        var inner = await w.Base.ConnectAsync("https://10.0.0.5", ConnectRules.NewKey(), "Inner", "google");
        await w.Base.LinkSignInAsync(inner, "https://10.0.0.5", "inner-client");
        var ticked = await w.Base.ConnectAsync("https://10.0.0.6", ConnectRules.NewKey(), "Ticked", "google");
        await w.Base.LinkSignInAsync(ticked, "https://10.0.0.6", "ticked-client", onLocalNetwork: true);
        await w.Base.ConnectAsync("https://bare.example.com", ConnectRules.NewKey(), "Bare", "google");          // no sign-in client: there is nothing to sign the order for

        var page = await w.VisitAsync();
        Assert.Contains("Not reached", World.Row(page.Html, "Inner"));
        Assert.Contains("Not reached", World.Row(page.Html, "Bare"));
        Assert.Contains("Loses Google", World.Row(page.Html, "Ticked"));
        Assert.DoesNotContain(w.Apps.Calls, c => c.Origin is "https://10.0.0.5" or "https://bare.example.com");
        Assert.Equal(1, w.Apps.Policies.Count(p => p.AllowPrivate));
    }

    [Fact]
    public async Task The_first_order_ever_for_an_algorithm_makes_the_signing_key_and_the_page_shows()
    {
        await using var w = await World.StartAsync();
        // an app that wants RS256, for which this centre never signed anything: the key is made while the page asks
        await w.Base.Host.Centre.Data.ExecAsync("update oidc_apps set id_token_signed_response_alg = 'RS256' where client_id = 'todo-client'", CancellationToken.None);
        await w.Base.Host.Centre.Data.ExecAsync("delete from oidc_keys where alg = 'RS256'", CancellationToken.None);
        var page = await w.VisitAsync();
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("Loses Google", World.Row(page.Html, "Todo"));
    }

    [Fact]
    public async Task Another_person_learns_the_name_of_an_app_only_when_it_holds_a_connection_for_them()
    {
        await using var w = await World.StartAsync();
        w.Apps.Says(GoogleWorld.Notes, "{\"connected\":false}");
        var member = await w.VisitAsync(w.Base.Host.Member);
        Assert.Contains("Loses Google", World.Row(member.Html, "Todo"));
        Assert.DoesNotContain(GoogleWorld.Notes, member.Html);          // no connection and no role there: not named
        Assert.Contains(GoogleWorld.Notes, (await w.VisitAsync()).Html);          // the owner sees every app
    }

    [Fact]
    public async Task An_app_that_is_not_the_persons_and_was_not_reached_is_said_without_its_name_and_the_button_stays()
    {
        await using var w = await World.StartAsync();
        w.Apps.Says(GoogleWorld.Todo, "{\"connected\":false}");
        w.Apps.Fails(GoogleWorld.Notes);
        var member = await w.VisitAsync(w.Base.Host.Member);
        Assert.Contains("Not reached", World.Row(member.Html, "Another app"));
        Assert.DoesNotContain(GoogleWorld.Notes, member.Html);
        Assert.DoesNotContain(">Notes<", member.Html);
        var done = await w.PressAsAsync(w.Base.Host.Member, OldInstall.MemberId, member.Html);
        Assert.Contains("Not reached", World.Row(done.Html, "Another app"));
        Assert.DoesNotContain(GoogleWorld.Notes, done.Html);
        // the owner sees which one it is, and nothing is said twice
        var owner = await w.VisitAsync();
        Assert.Contains("Not reached", World.Row(owner.Html, "Notes"));
        Assert.DoesNotContain("Another app", owner.Html);
        // an app that answers, or that could never hold a connection, leaves no such line
        w.Apps.Says(GoogleWorld.Notes, "{\"connected\":false}");
        await w.Base.ConnectAsync("https://plain.example.com", ConnectRules.NewKey(), "Plain", "google");
        Assert.DoesNotContain("Another app", (await w.VisitAsync(w.Base.Host.Member)).Html);
    }

    /// <summary>With the real client of the centre (not the stand-in): its own five seconds are the logout token's and must not cut a revoke that takes longer.</summary>
    [Fact]
    public async Task A_revoke_that_takes_longer_than_the_clients_own_five_seconds_still_counts_and_the_logout_token_keeps_them()
    {
        await using var w = await World.StartAsync();
        var http = w.Base.Host.Centre.Kit.App.Services.GetRequiredService<IssuerHttp>();
        http.Create = IssuerHttp.Guarded;
        using var listener = new System.Net.Sockets.TcpListener(IPAddress.Loopback, 0);
        listener.Start();
        var answers = Task.Run(async () =>
        {
            using var socket = await listener.AcceptTcpClientAsync();
            var stream = socket.GetStream();
            await stream.ReadAtLeastAsync(new byte[16384], 1);
            await Task.Delay(TimeSpan.FromSeconds(6));
            const string body = "{\"revoked\":true}";
            await stream.WriteAsync(System.Text.Encoding.ASCII.GetBytes($"HTTP/1.1 200 OK\r\nContent-Type: application/json\r\nContent-Length: {body.Length}\r\nConnection: close\r\n\r\n{body}"));
        });
        var app = new GoogleTarget(Guid.NewGuid(), "Slow", $"http://127.0.0.1:{((IPEndPoint)listener.LocalEndpoint).Port}", "slow-client", "RS256", AllowPrivate: false);
        var caller = w.Base.Host.Centre.Kit.App.Services.GetRequiredService<GoogleGrantCaller>();
        Assert.True(await caller.AskAsync(app, "http://localhost:5000", Guid.NewGuid(), GoogleGrantCaller.Revoke, CancellationToken.None));
        await answers;
        using var logout = IssuerHttp.Guarded(IssuerNetPolicy.For(false, null));
        Assert.Equal(TimeSpan.FromSeconds(5), logout.Timeout);
    }

    [Fact]
    public async Task One_person_has_ten_rounds_a_minute_and_takes_none_from_another()
    {
        await using var w = await World.StartAsync();
        for (var i = 0; i < AskGoogleGrant.PerMinute; i++) Assert.Equal(HttpStatusCode.OK, (await w.VisitAsync(w.Base.Host.Member)).Status);
        var asked = w.Apps.Calls.Count;
        Assert.NotEqual(HttpStatusCode.OK, (await w.VisitAsync(w.Base.Host.Member)).Status);
        Assert.Equal(asked, w.Apps.Calls.Count);          // refused before any app is asked
        Assert.Equal(HttpStatusCode.OK, (await w.VisitAsync()).Status);
    }

    [Fact]
    public async Task It_is_only_ever_about_the_persons_own_grant()
    {
        await using var w = await World.StartAsync();
        // nobody without a session
        await w.Base.Host.GetAsync(GoogleEndPage.Address, null);
        Assert.Empty(w.Apps.Calls);
        // a member ends their own, and the order names them alone, whatever the form carries
        var mine = await w.VisitAsync(w.Base.Host.Member);
        Assert.Equal(HttpStatusCode.OK, mine.Status);
        await w.PressAsAsync(w.Base.Host.Member, OldInstall.MemberId, mine.Html, ("sub", w.OwnerSub.ToString()), ("person", OldInstall.OwnerId.ToString()));
        Assert.Contains(w.Apps.Calls, c => c.Action == "revoke");
        Assert.All(w.Apps.Calls, c => Assert.Equal(w.MemberSub.ToString(), c.Jwt.Subject));
        w.Apps.Calls.Clear();
        // the owner's visit and press name the owner alone, whatever the form carries
        var page = await w.VisitAsync();
        await w.PressAsync(page.Html, ("sub", w.MemberSub.ToString()), ("person", OldInstall.MemberId.ToString()));
        Assert.NotEmpty(w.Apps.Calls);
        Assert.All(w.Apps.Calls, c => Assert.Equal(w.OwnerSub.ToString(), c.Jwt.Subject));
        Assert.Contains(w.Apps.Calls, c => c.Action == "revoke");
    }
}
