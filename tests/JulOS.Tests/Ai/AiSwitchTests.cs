using System.Collections.Concurrent;
using System.Net;
using System.Text;
using System.Text.RegularExpressions;
using Base.Data;
using Base.Web;
using Microsoft.AspNetCore.TestHost;
using JulOS.Ai;
using JulOS.Hub;
using JulOS.Tests.Google;
using JulOS.Tests.Hub;
using JulOS.Tests.Import;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;

namespace JulOS.Tests.Ai;

/// <summary>
/// Settings, AI, JulOS: the two AI switches of every linked app (base decision 1064): the rows of every state, set one, set all but Finanzen, the way back, wrong and missing answers, who may press, and an order that base's own check accepts.
/// Every app is a stand-in in this process.
/// </summary>
public partial class AiSwitchTests
{
    private const string Page = "/settings/ai-julos";
    private const string Cal = "https://cal.example.com", Money = "https://money.example.com", Todo = "https://todo.example.com";

    [GeneratedRegex("name=\"have\" value=\"([^\"]*)\"")] private static partial Regex HaveField();
    [GeneratedRegex("name=\"undo\" value=\"([^\"]*)\"")] private static partial Regex UndoField();

    /// <summary>The linked apps' door: each keeps its two values and answers with what it has stored, like base's.</summary>
    private sealed class FakeAiApps : HttpMessageHandler
    {
        public sealed record State(bool Ai = true, bool Linked = true, bool Enabled = false, bool? Tools = false);

        public ConcurrentDictionary<string, State> Stored { get; } = new();
        public ConcurrentDictionary<string, Func<CancellationToken, Task<HttpResponseMessage>>> Answer { get; } = new();
        public ConcurrentQueue<(Uri Url, string Token, int Fields)> Calls { get; } = new();

        public static HttpResponseMessage Json(string body, HttpStatusCode status = HttpStatusCode.OK) => new(status) { Content = new StringContent(body, Encoding.UTF8, "application/json") };

        public void Says(string origin, string body, HttpStatusCode status = HttpStatusCode.OK) => Answer[origin] = _ => Task.FromResult(Json(body, status));

        protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
        {
            var form = QueryHelpers.ParseQuery(await request.Content!.ReadAsStringAsync(ct));
            var token = form["token"].ToString();
            Calls.Enqueue((request.RequestUri!, token, form.Count));
            var origin = request.RequestUri!.GetLeftPart(UriPartial.Authority);
            if (Answer.TryGetValue(origin, out var answer)) return await answer(ct);
            var jwt = new JsonWebToken(token);
            var state = Stored.GetOrAdd(origin, new State());
            if (jwt.TryGetPayloadValue<bool>("enabled", out var enabled)) state = state with { Enabled = enabled };
            if (jwt.TryGetPayloadValue<bool>("tools", out var tools) && state.Tools is not null) state = state with { Tools = tools };
            Stored[origin] = state;
            return Json($$"""{"ai":{{Flag(state.Ai)}},"linked":{{Flag(state.Linked)}},"enabled":{{Flag(state.Enabled)}},"tools":{{(state.Tools is { } t ? Flag(t) : "null")}}}""");
        }

        private static string Flag(bool on) => on ? "true" : "false";
    }

    private sealed class World : IAsyncDisposable
    {
        public GoogleWorld Base = null!;
        public readonly FakeAiApps Apps = new();
        public Guid CalApp, MoneyApp, TodoApp, OwnerSub, MemberSub;

        public static async Task<World> StartAsync()
        {
            var w = new World { Base = await GoogleWorld.StartAsync(client: false) };
            w.CalApp = await w.LinkAsync(Cal, "Calendar", "calendar");
            w.MoneyApp = await w.LinkAsync(Money, "Finance", "finance");
            w.TodoApp = await w.LinkAsync(Todo, null, "todo");
            w.OwnerSub = await w.Base.SubAsync(OldInstall.OwnerId);
            w.MemberSub = await w.Base.SubAsync(OldInstall.MemberId);
            w.Base.Host.Centre.Kit.App.Services.GetRequiredService<IssuerHttp>().Create = _ => new HttpClient(w.Apps, disposeHandler: false);
            return w;
        }

        /// <summary>Links an app (a null name: the Todo link of the world already is there) and gives it its sign-in client; returns that client's id.</summary>
        private async Task<Guid> LinkAsync(string origin, string? name, string catalog)
        {
            var link = name is null ? Base.TodoId : await Base.ConnectAsync(origin, Base_NewKey(), name, "report");
            await Base.LinkSignInAsync(link, origin, catalog + "-client");
            await Base.Host.Centre.Data.ExecAsync("update app_links set app_id = $2 where connected_app_id = $1", CancellationToken.None, link, catalog);
            await Base.Host.Centre.Data.ExecAsync("update oidc_apps set name = $2 where client_id = $1", CancellationToken.None, catalog + "-client", name ?? "Todo");
            return await Base.Host.ScalarAsync<Guid>("select oidc_app_id from app_links where connected_app_id = $1", link);
        }

        private static string Base_NewKey() => global::Base.Accounts.ConnectRules.NewKey();

        public Task<Links.LinksHost.R> VisitAsync(string? session = null) => Base.Host.GetAsync(Page, session ?? Base.Host.Owner);

        public Task<Links.LinksHost.R> PressAsync(string what, string have, params (string, string)[] more) => PressAsAsync(Base.Host.Owner, what, have, more);

        public async Task<Links.LinksHost.R> PressAsAsync(string session, string what, string have, params (string, string)[] more)
        {
            var token = WebUtility.HtmlDecode(Regex.Match((await VisitAsync(session)).Html, "name=\"_token\" value=\"([^\"]*)\"").Groups[1].Value);
            return await Base.Host.PostAsync(Page, session, null, [("_token", token), ("do", what), ("have", have), .. more]);
        }

        public static string Have(Links.LinksHost.R page) => HaveField().Matches(page.Html).Select(m => m.Groups[1].Value).First();

        /// <summary>The row of an app in an answer of the page.</summary>
        public static string Row(string html, string name) => Regex.Matches(html, "<tr\\b.*?</tr>", RegexOptions.Singleline).Select(m => m.Value).Single(r => r.Contains(">" + name + "<"));

        public ValueTask DisposeAsync() => Base.DisposeAsync();
    }

    private static bool Checked(string row, string label) => Regex.IsMatch(row, "<input[^>]*checked[^>]*>(?:(?!</label>).)*" + label, RegexOptions.Singleline);

    private static bool Has(string row, string label) => row.Contains(">" + label + "<");

    [Fact]
    public async Task The_page_stands_at_once_with_every_row_and_no_switch_and_asks_nothing_until_the_script_presses()
    {
        await using var w = await World.StartAsync();
        var page = await w.VisitAsync();
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("loading", World.Row(page.Html, "Calendar"));
        Assert.DoesNotContain("switch-none", page.Html);          // while the apps are asked every line keeps its place

        Assert.DoesNotContain("name=\"was\"", page.Html);
        Assert.Contains("<b-autostart", page.Html);
        Assert.Contains("one by one only", World.Row(page.Html, "Finance"));
        Assert.Empty(w.Apps.Calls);

        // decision 878: the answers change words and switches where they stand, so what a row is made of is there before and after
        foreach (var origin in new[] { Cal, Money, Todo }) w.Apps.Says(origin, "not json");
        var after = await w.PressAsync("stand", "");
        foreach (var name in new[] { "Calendar", "Finance", "Todo" })
        {
            Assert.Equal(Parts(World.Row(page.Html, name)), Parts(World.Row(after.Html, name)));
            // the key's room is there from the start, the key is seen only where the app did not answer, and the row says it in the warning colour
            Assert.Contains("ai-nokey", World.Row(page.Html, name));
            Assert.DoesNotContain("ai-nokey", World.Row(after.Html, name));
            Assert.Contains("switch-red", World.Row(after.Html, name));
            Assert.DoesNotContain("switch-red", World.Row(page.Html, name));
        }
    }

    /// <summary>How often each thing a person sees stands in a row: the note, the key and its icon, the two switches.</summary>
    private static int[] Parts(string row) => [.. new[] { "<small", "<button", "<svg", "<a ", "type=\"checkbox\"", "class=\"sw\"", "<p[ >]", "<form" }.Select(p => Regex.Matches(row, p).Count)];

    [Fact]
    public async Task The_card_switch_counts_at_once_and_the_page_has_no_save_of_its_own()
    {
        await using var w = await World.StartAsync();
        var html = (await w.VisitAsync()).Html;
        var card = Regex.Matches(html, "<form[^>]*>.*?</form>", RegexOptions.Singleline).Select(m => m.Value).Single(f => f.Contains("name=\"cards\""));
        Assert.Contains("data-autosave", card);
        Assert.Contains("autosave-save", card);          // the small key of a page without script, inside the card's own form
        Assert.DoesNotContain("aicards-form", html);
    }

    [Fact]
    public async Task Every_answer_of_an_app_gives_its_row_its_own_state()
    {
        await using var w = await World.StartAsync();
        w.Apps.Stored[Cal] = new(Enabled: true, Tools: null);
        w.Apps.Stored[Money] = new(Ai: false, Tools: true);
        w.Apps.Stored[Todo] = new(Linked: false);
        var page = await w.PressAsync("stand", "");
        var cal = World.Row(page.Html, "Calendar");
        Assert.True(Checked(cal, "Uses the AI"));
        Assert.DoesNotContain("name=\"was\" value=\"tun\"", cal);          // no such switch: it stays pale
        var money = World.Row(page.Html, "Finance");
        Assert.False(Checked(money, "Uses the AI"));
        Assert.Contains("disabled", money);          // a switch the app does not have stays pale, so the row keeps its height
        Assert.DoesNotContain("name=\"was\" value=\"use\"", money);
        Assert.DoesNotContain("switch-none", page.Html);
        Assert.True(Checked(money, "AI may do things"));
        var todo = World.Row(page.Html, "Todo");
        Assert.Contains("href=\"" + Todo + "/settings/outside/ai/allow\"", todo);
        Assert.DoesNotContain("name=\"was\" value=\"use\"", todo);
        Assert.Contains("switch-word", todo);          // the column's word beside the key on a phone
        Assert.Contains("1 of 3 use the AI", page.Html);

        foreach (var (body, status, said) in new[]
        {
            ("""{"error":"hub.no_person","message":"This person has no account in this app."}""", HttpStatusCode.NotFound, "never opened"),
            ("""{"error":"not_found","message":"Not found."}""", HttpStatusCode.NotFound, "cannot be switched from here yet"),
            ("", HttpStatusCode.NotFound, "cannot be switched from here yet"),
            ("""{"ai":true}""", HttpStatusCode.OK, "not answering right now"),
            ("not json", HttpStatusCode.OK, "not answering right now"),
            ("""{"ai":true,"linked":true,"enabled":true,"tools":"yes"}""", HttpStatusCode.OK, "not answering right now"),
            ("""{"ai":true,"linked":true,"enabled":true,"tools":true}""", HttpStatusCode.InternalServerError, "not answering right now"),
            ("""{"ai":true,"linked":true,"enabled":true,"tools":true}""", HttpStatusCode.Found, "not answering right now"),
            ("{\"x\":\"" + new string('a', AiPaths.AnswerCap) + "\"}", HttpStatusCode.OK, "not answering right now"),
        })
        {
            w.Apps.Says(Cal, body, status);
            var row = World.Row((await w.PressAsync("nochmal", "", ("app", w.CalApp.ToString()))).Html, "Calendar");
            Assert.Contains(said, row);
            Assert.DoesNotContain("name=\"was\"", row);
            Assert.Contains("disabled", row);          // both switches pale, so the row keeps its height
        }
    }

    [Fact]
    public async Task With_no_AI_app_connected_an_app_without_a_link_to_the_AI_says_so_and_offers_no_key()
    {
        await using var w = await World.StartAsync();
        w.Base.Host.Ai.Connected = false;
        w.Apps.Stored[Todo] = new(Linked: false);
        var todo = World.Row((await w.PressAsync("stand", "")).Html, "Todo");
        Assert.Contains("no AI app connected yet", todo);
        Assert.DoesNotContain("/settings/outside/ai/allow", todo);
    }

    [Fact]
    public async Task An_app_that_never_answers_holds_the_others_only_as_long_as_the_time_it_has()
    {
        await using var w = await World.StartAsync();
        var caller = w.Base.Host.Centre.Kit.App.Services.GetRequiredService<AiChoiceCaller>();
        Assert.Equal(TimeSpan.FromSeconds(3), caller.Timeout);
        caller.Timeout = TimeSpan.FromMilliseconds(200);
        w.Apps.Answer[Cal] = async _ => { await Task.Delay(Timeout.InfiniteTimeSpan); return FakeAiApps.Json("{}"); };
        var page = await w.PressAsync("stand", "");
        Assert.Contains("not answering right now", World.Row(page.Html, "Calendar"));
        Assert.Contains("name=\"was\"", World.Row(page.Html, "Todo"));
    }

    [Fact]
    public async Task A_switch_sends_one_order_shows_what_the_app_answers_and_writes_one_line_of_history()
    {
        await using var w = await World.StartAsync();
        var have = World.Have(await w.PressAsync("stand", ""));
        w.Apps.Calls.Clear();
        var page = await w.PressAsync("set", have, ("app", w.CalApp.ToString()), ("was", "use"), ("an", "1"));
        var call = Assert.Single(w.Apps.Calls);
        Assert.Equal(Cal + "/api/auth/hub/ai-choice", call.Url.ToString());
        Assert.Equal(1, call.Fields);
        Assert.True(Checked(World.Row(page.Html, "Calendar"), "Uses the AI"));
        Assert.Contains("1 of 3 use the AI", page.Html);
        Assert.Equal("KI in Calendar: an", await w.Base.Host.ScalarAsync<string>("select detail from account_audit where event = 'ai.choice.set'"));

        // the app answers something else than asked: that is what is shown
        w.Apps.Says(Cal, """{"ai":true,"linked":true,"enabled":false,"tools":false}""");
        var other = await w.PressAsync("set", World.Have(page), ("app", w.CalApp.ToString()), ("was", "use"), ("an", "1"));
        Assert.False(Checked(World.Row(other.Html, "Calendar"), "Uses the AI"));
    }

    [Fact]
    public async Task A_set_that_is_not_confirmed_leaves_the_switch_where_it_was_and_says_so_at_the_row()
    {
        await using var w = await World.StartAsync();
        var have = World.Have(await w.PressAsync("stand", ""));
        w.Apps.Says(Cal, "", HttpStatusCode.InternalServerError);
        var row = World.Row((await w.PressAsync("set", have, ("app", w.CalApp.ToString()), ("was", "use"), ("an", "1"))).Html, "Calendar");
        Assert.Contains("That did not work.", row);
        Assert.False(Checked(row, "Uses the AI"));
        Assert.EndsWith("(nicht bestätigt)", await w.Base.Host.ScalarAsync<string>("select detail from account_audit where event = 'ai.choice.set'"));
    }

    [Fact]
    public async Task All_on_takes_every_app_but_Finanzen_and_the_way_back_restores_what_was_there_once()
    {
        await using var w = await World.StartAsync();
        w.Apps.Stored[Cal] = new(Enabled: true);
        var have = World.Have(await w.PressAsync("stand", ""));
        w.Apps.Calls.Clear();
        var all = await w.PressAsync("alle", have);
        Assert.Equal([Cal, Todo], w.Apps.Calls.Select(c => c.Url.GetLeftPart(UriPartial.Authority)).Order());
        Assert.Equal(new(Enabled: true, Tools: true), w.Apps.Stored[Todo]);
        Assert.Equal(new(), w.Apps.Stored[Money]);
        Assert.Contains("All on", all.Html);
        var undo = UndoField().Match(all.Html).Groups[1].Value;
        var back = await w.PressAsync("zurueck", World.Have(all), ("undo", undo));
        Assert.Equal(new(Enabled: true), w.Apps.Stored[Cal]);
        Assert.Equal(new(), w.Apps.Stored[Todo]);
        Assert.DoesNotContain("name=\"undo\"", back.Html);
    }

    [Fact]
    public async Task The_order_is_one_that_base_accepts_with_exactly_the_claims_of_the_contract()
    {
        await using var w = await World.StartAsync();
        var have = World.Have(await w.PressAsync("stand", ""));
        await w.PressAsync("set", have, ("app", w.CalApp.ToString()), ("was", "tun"), ("an", "1"));
        var calls = w.Apps.Calls.Where(c => c.Url.Host == "cal.example.com").ToList();
        var time = TimeProvider.System;
        var toCentre = new Forward(new HttpMessageInvoker(w.Base.Host.Centre.Kit.App.GetTestServer().CreateHandler()));
        var directory = new HubDirectory(time, toCentre);
        var meta = await directory.DiscoverAsync(OldInstall.IssuerAddress);
        Assert.True(meta.Ok);
        var tokens = new HubTokens(directory, time);
        foreach (var (call, set) in new[] { (calls[0], false), (calls[1], true) })
        {
            var order = await tokens.ValidateAiChoiceAsync(call.Token, meta.Value, "calendar-client");
            Assert.True(order.Ok);
            Assert.Equal((w.OwnerSub.ToString(), set, (bool?)null, set ? true : (bool?)null), (order.Value.Sub, order.Value.Set, order.Value.Enabled, order.Value.Tools));
            Assert.False((await tokens.ValidateAiChoiceAsync(call.Token, meta.Value, "todo-client")).Ok);
            var jwt = new JsonWebToken(call.Token);
            Assert.Equal("ai-choice+jwt", jwt.Typ);
            Assert.Equal(120, (jwt.ValidTo - jwt.IssuedAt).TotalSeconds);
            string[] names = ["iss", "aud", "sub", "iat", "exp", "jti", "action", .. set ? ["tools"] : Array.Empty<string>()];
            Assert.Equal(names.Order(), jwt.Claims.Select(c => c.Type).Order());
        }
        Assert.NotEqual(new JsonWebToken(calls[0].Token).Id, new JsonWebToken(calls[1].Token).Id);
    }

    private sealed class Forward(HttpMessageInvoker inner) : HttpMessageHandler
    {
        protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct) => inner.SendAsync(request, ct);
    }

    [Fact]
    public async Task A_person_sees_and_changes_only_the_apps_they_have_a_role_in_and_only_their_own_values()
    {
        await using var w = await World.StartAsync();
        await w.Base.Host.Centre.Data.ExecAsync("insert into oidc_roles (app_id, user_id, role) values ($1, $2, 'member')", CancellationToken.None, w.CalApp, OldInstall.MemberId);
        var page = await w.VisitAsync(w.Base.Host.Member);
        World.Row(page.Html, "Calendar");
        Assert.DoesNotContain(">Finance<", page.Html);
        Assert.DoesNotContain(">Todo<", page.Html);

        await w.PressAsAsync(w.Base.Host.Member, "set", "", ("app", w.MoneyApp.ToString()), ("was", "use"), ("an", "1"));
        Assert.Empty(w.Apps.Calls);
        await w.PressAsAsync(w.Base.Host.Member, "stand", "");
        Assert.Equal(w.MemberSub.ToString(), new JsonWebToken(Assert.Single(w.Apps.Calls).Token).Subject);
    }

    [Fact]
    public async Task No_access_token_and_no_post_without_a_session_reaches_the_apps()
    {
        await using var w = await World.StartAsync();
        foreach (var bearer in new[] { "made-up-access-token", null })
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, Page) { Content = new FormUrlEncodedContent([new("do", "stand"), new("have", "")]) };
            if (bearer is not null) request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + bearer);
            using var response = await w.Base.Host.Centre.Client.SendAsync(request);
            Assert.NotEqual(HttpStatusCode.OK, response.StatusCode);
        }
        Assert.Empty(w.Apps.Calls);
    }

    [Fact]
    public async Task A_revoked_link_is_not_in_the_list_and_is_not_asked()
    {
        await using var w = await World.StartAsync();
        await w.Base.Host.Centre.Data.ExecAsync("update connected_apps set revoked_at = now() where origin = $1", CancellationToken.None, Cal);
        var page = await w.PressAsync("stand", "");
        Assert.DoesNotContain(">Calendar<", page.Html);
        Assert.DoesNotContain(w.Apps.Calls, c => c.Url.Host == "cal.example.com");
    }

    [Fact]
    public async Task One_person_has_a_limit_of_presses_in_a_minute()
    {
        await using var w = await World.StartAsync();
        for (var i = 0; i < SendAiOrders.AsksPerMinute; i++) await w.PressAsync("stand", "");
        var before = w.Apps.Calls.Count;
        await w.PressAsync("stand", "");
        Assert.Equal(before, w.Apps.Calls.Count);
    }
}
