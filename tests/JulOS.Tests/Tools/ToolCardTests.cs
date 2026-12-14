using System.Net;
using System.Text.Json;
using JulOS.Tests.Import;
using JulOS.Tools;

namespace JulOS.Tests.Tools;

/// <summary>
/// The press of a suggestion card of the AI app (decision 110, docs/TOOL-STATEMENTS.md section 10): a proposal of kind card is approved at once and its statement says via card, unless it is dangerous or the person is over 30 presses an hour; a card id is used once,
/// a press must be fresh, the client needs the right to the tool, and a press is always one person's.
/// </summary>
public class ToolCardTests
{
    private static Task<ToolsHost.Answer> CardAsync(ToolsHost h, string id, DateTimeOffset? at = null, string tool = "save_item", string arguments = "{\"title\":\"x\"}", string danger = "routine", Guid? sub = null, string? client = ToolsHost.ClientA, string kind = "card") =>
        h.SendAsync(HttpMethod.Post, ToolPaths.Proposals, JsonSerializer.Serialize(new Dictionary<string, object?>
        {
            ["sub"] = (sub ?? OldInstall.MemberSub).ToString(), ["app"] = h.AppAddress, ["kind"] = kind, ["tool"] = tool, ["arguments"] = JsonDocument.Parse(arguments).RootElement, ["danger"] = danger, ["title"] = "Add an entry",
            ["card"] = new Dictionary<string, object?> { ["id"] = id, ["confirmedAt"] = (at ?? h.Clock.GetUtcNow()).ToString("O") },
        }), client);

    private static Task<long> CountAsync(ToolsHost h, string table) => h.Data.ScalarAsync<long>($"select count(*) from {table}");

    [Fact]
    public async Task An_approved_card_signs_via_card_runs_once_and_leaves_a_history_line()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var made = await CardAsync(h, "card-0001");
        Assert.Equal(HttpStatusCode.Created, made.Status);
        Assert.Equal("approved", made.Text("state"));
        var id = ToolsHost.ProposalOf(made);
        Assert.Equal("approved", (await h.SendAsync(HttpMethod.Get, ToolPaths.Proposals + "/" + id)).Text("state"));
        Assert.True(await h.Data.ScalarAsync<bool>("select card from tool_proposals where id = $1", id));

        // the statement is a normal approved one for exactly these values, and it says where the yes came from
        var statement = await h.StatementAsync(proposal: id);
        Assert.Equal("approved", statement.Text("mode"));
        var claims = ToolsHost.Claims(statement.Text("statement")!);
        Assert.Equal("card", claims.GetProperty("via").GetString());
        Assert.Equal(ToolsHost.Fingerprint("{\"title\":\"x\"}"), claims.GetProperty("args").GetString());
        Assert.False(claims.TryGetProperty("stp", out _) || claims.TryGetProperty("chat", out _));
        // other values never ride on the card, and the card runs once
        Assert.Equal("approval_not_usable", (await h.StatementAsync(arguments: "{\"title\":\"other\"}", proposal: id)).Code);
        Assert.Equal("approval_not_usable", (await h.StatementAsync(proposal: id)).Code);

        // the history of the person says it; the sealed values are wiped once taken
        Assert.Contains(id.ToString(), await h.Data.ScalarAsync<string>("select string_agg(detail, ' | ') from account_audit where event = 'tool.card'"));
        Assert.Null(await h.Data.ScalarAsync<byte[]?>("select args_sealed from tool_proposals where id = $1", id));
        Assert.Contains("history.tool.card = Confirmed in the AI app", await File.ReadAllTextAsync(TextFile("en")));
        Assert.Contains("history.tool.card = Bestätigt in der KI-App", await File.ReadAllTextAsync(TextFile("de")));
    }

    [Fact]
    public async Task A_normal_approval_never_says_via_card()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var id = ToolsHost.ProposalOf(await h.ProposeAsync());
        var person = await h.PersonAsync(OldInstall.MemberId);
        await person.PostAsync("/approvals/" + id, false, ("do", "once"), ("fingerprint", await h.FingerprintOfAsync(id)));
        var claims = ToolsHost.Claims((await h.StatementAsync(proposal: id)).Text("statement")!);
        Assert.False(claims.TryGetProperty("via", out _));
    }

    [Fact]
    public async Task A_card_id_is_used_once_per_client_also_after_a_fallback()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        Assert.Equal("approved", (await CardAsync(h, "card-0001")).Text("state"));
        var again = await CardAsync(h, "card-0001", arguments: "{\"title\":\"y\"}");
        Assert.Equal(HttpStatusCode.Conflict, again.Status);
        Assert.Equal("card_used", again.Code);
        Assert.Equal(1, await CountAsync(h, "tool_proposals"));
        // a dangerous press waits, and its id is spent all the same
        Assert.Equal("waiting", (await CardAsync(h, "card-0002", tool: "delete_item", danger: "dangerous")).Text("state"));
        Assert.Equal("card_used", (await CardAsync(h, "card-0002", tool: "delete_item", danger: "dangerous")).Code);
        // the id is the client's: another client may use the same text
        await h.ClientAsync("propose", ToolsHost.ClientB);
        Assert.Equal("approved", (await CardAsync(h, "card-0001", client: ToolsHost.ClientB)).Text("state"));
    }

    [Fact]
    public async Task A_stale_or_future_press_is_refused_and_nothing_is_stored()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var now = h.Clock.GetUtcNow();
        foreach (var (id, at) in new[] { ("old-1", now - TimeSpan.FromSeconds(61)), ("old-2", now - TimeSpan.FromDays(1)), ("future-1", now + TimeSpan.FromMinutes(2)), ("future-2", now + TimeSpan.FromHours(1)) })
        {
            var answer = await CardAsync(h, id, at);
            Assert.Equal(HttpStatusCode.BadRequest, answer.Status);
            Assert.Equal("card_stale", answer.Code);
        }
        Assert.Equal(0, await CountAsync(h, "tool_proposals"));
        Assert.Equal(0, await CountAsync(h, "tool_cards"));          // a refused press does not spend its id
        Assert.Equal("approved", (await CardAsync(h, "old-1", now - TimeSpan.FromSeconds(55))).Text("state"));
    }

    [Fact]
    public async Task A_card_needs_the_right_to_the_tool_like_any_request_and_stores_nothing_without_it()
    {
        await using var h = await ToolsHost.StartAsync();
        foreach (var level in new[] { "none", "read" })
        {
            await h.ClientAsync(level);
            var answer = await CardAsync(h, "card-" + level);
            Assert.Equal(HttpStatusCode.Forbidden, answer.Status);
            Assert.Equal("not_permitted", answer.Code);
        }
        Assert.Equal(0, await CountAsync(h, "tool_proposals"));
        Assert.Equal(0, await CountAsync(h, "tool_cards"));
        Assert.Equal(0, await CountAsync(h, "account_audit where event = 'tool.card'"));
        // a person without a role is not found, as for any request
        await h.ClientAsync("propose");
        Assert.Equal(HttpStatusCode.NotFound, (await CardAsync(h, "card-guest", sub: OldInstall.GuestSub)).Status);
        Assert.Equal(0, await CountAsync(h, "tool_cards"));
    }

    [Fact]
    public async Task A_dangerous_tool_never_becomes_a_card_it_waits_for_the_person()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var made = await CardAsync(h, "card-0001", tool: "delete_item", arguments: "{\"id\":7}", danger: "dangerous");
        Assert.Equal(HttpStatusCode.Created, made.Status);
        Assert.Equal("waiting", made.Text("state"));
        var id = ToolsHost.ProposalOf(made);
        Assert.False(await h.Data.ScalarAsync<bool>("select card from tool_proposals where id = $1", id));
        Assert.Equal(0, await CountAsync(h, "account_audit where event = 'tool.card'"));
        // nothing runs before the person's own Allow: the statement is refused, then signed without via
        Assert.Equal("approval_not_usable", (await h.StatementAsync(tool: "delete_item", arguments: "{\"id\":7}", proposal: id)).Code);
        var person = await h.PersonAsync(OldInstall.MemberId);
        await person.PostAsync("/approvals/" + id, false, ("do", "once"), ("fingerprint", await h.FingerprintOfAsync(id)));
        var claims = ToolsHost.Claims((await h.StatementAsync(tool: "delete_item", arguments: "{\"id\":7}", proposal: id)).Text("statement")!);
        Assert.False(claims.TryGetProperty("via", out _));
        // the same values asked again as a card while they wait are no new yes
        var again = await CardAsync(h, "card-0002", tool: "save_item", arguments: "{\"title\":\"z\"}");
        Assert.Equal("approved", again.Text("state"));
        var waiting = ToolsHost.ProposalOf(await CardAsync(h, "card-0003", tool: "delete_item", arguments: "{\"id\":8}", danger: "dangerous"));
        var same = await CardAsync(h, "card-0004", tool: "delete_item", arguments: "{\"id\":8}", danger: "routine");
        Assert.Equal(waiting, ToolsHost.ProposalOf(same));
        Assert.Equal("waiting", same.Text("state"));
    }

    [Fact]
    public async Task The_31st_press_in_an_hour_waits_for_the_person_and_the_hour_runs_out()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        for (var i = 1; i <= 30; i++)
        {
            var made = await CardAsync(h, "card-" + i, arguments: "{\"n\":" + i + "}");
            Assert.True(made.Text("state") == "approved", i + ": " + made.Raw);
            await h.StatementAsync(arguments: "{\"n\":" + i + "}", proposal: ToolsHost.ProposalOf(made));          // run it, so the card is not left open
        }
        var thirtyFirst = await CardAsync(h, "card-31", arguments: "{\"n\":31}");
        Assert.Equal(HttpStatusCode.Created, thirtyFirst.Status);
        Assert.Equal("waiting", thirtyFirst.Text("state"));
        Assert.False(await h.Data.ScalarAsync<bool>("select card from tool_proposals where id = $1", ToolsHost.ProposalOf(thirtyFirst)));
        Assert.Equal(30, await CountAsync(h, "account_audit where event = 'tool.card'"));
        // the card of the 31st is spent, but an hour later the next press is approved again
        Assert.Equal("card_used", (await CardAsync(h, "card-31", arguments: "{\"n\":32}")).Code);
        h.Clock.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal("approved", (await CardAsync(h, "card-32", arguments: "{\"n\":32}")).Text("state"));
    }

    [Fact]
    public async Task Another_person_can_neither_confirm_nor_use_nor_see_a_card_of_a_person()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var id = ToolsHost.ProposalOf(await CardAsync(h, "card-0001"));
        // the owner of the centre has a role in every app, but the client belongs to the member: a press for the owner on it is refused and stores nothing
        var other = await CardAsync(h, "card-owner", sub: OldInstall.OwnerSub);
        Assert.Equal(HttpStatusCode.Forbidden, other.Status);
        Assert.Equal("person_mismatch", other.Code);
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_cards where card_id = 'card-owner'"));
        Assert.Equal(1, await CountAsync(h, "tool_proposals"));
        // the statement of the member's card is not given to a call for another person, and the other person's page does not know it
        Assert.Equal(HttpStatusCode.Forbidden, (await h.StatementAsync(proposal: id, sub: OldInstall.OwnerSub)).Status);
        var owner = await h.PersonAsync(OldInstall.OwnerId);
        using var sheet = await owner.GetAsync("/approvals/" + id);
        Assert.Equal(HttpStatusCode.NotFound, sheet.StatusCode);
        Assert.Equal("approved", await h.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", id));
        // the owner's own client makes its own card with the same id text
        await h.ClientAsync("propose", ToolsHost.ClientB);
        await h.Data.ExecAsync("update tool_clients set user_id = $1 where via_client = $2", OldInstall.OwnerId, ToolsHost.ClientB);
        Assert.Equal("approved", (await CardAsync(h, "card-0001", sub: OldInstall.OwnerSub, client: ToolsHost.ClientB)).Text("state"));
    }

    [Fact]
    public async Task A_card_press_with_missing_or_wrong_fields_is_a_bad_request_and_only_kind_card_carries_a_card()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        string Body(string kind, string? card) => "{\"sub\":\"" + OldInstall.MemberSub + "\",\"app\":\"" + h.AppAddress + "\",\"kind\":\"" + kind + "\",\"tool\":\"save_item\",\"arguments\":{},\"danger\":\"routine\"" + (card is null ? "" : ",\"card\":" + card) + "}";
        foreach (var body in new[]
        {
            Body("card", null), Body("card", "{}"), Body("card", "{\"id\":\"a b\",\"confirmedAt\":\"2026-12-13T10:00:00Z\"}"), Body("card", "{\"id\":\"ok\"}"),
            Body("card", "{\"id\":\"ok\",\"confirmedAt\":\"yesterday\"}"), Body("card", "{\"id\":\"" + new string('x', 65) + "\",\"confirmedAt\":\"2026-12-13T10:00:00Z\"}"),
            Body("agent", "{\"id\":\"ok\",\"confirmedAt\":\"2026-12-13T10:00:00Z\"}"),
        })
        {
            var answer = await h.SendAsync(HttpMethod.Post, ToolPaths.Proposals, body);
            Assert.Equal("bad_request", answer.Code);
        }
        Assert.Equal(0, await CountAsync(h, "tool_proposals"));
        Assert.Equal(0, await CountAsync(h, "tool_cards"));
    }

    [Fact]
    public async Task A_person_who_switched_cards_off_gets_a_waiting_request_without_via_and_the_id_is_spent()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var member = await h.PersonAsync(OldInstall.MemberId);
        var off = await member.PostAsync(CardPage, false);          // an unchecked switch posts no field
        Assert.Equal(HttpStatusCode.SeeOther, off.Status);
        Assert.Equal("false", await h.Data.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'tools.cards'", OldInstall.MemberId));

        var made = await CardAsync(h, "card-0001");
        Assert.Equal(HttpStatusCode.Created, made.Status);
        Assert.Equal("waiting", made.Text("state"));
        var id = ToolsHost.ProposalOf(made);
        Assert.False(await h.Data.ScalarAsync<bool>("select card from tool_proposals where id = $1", id));
        Assert.Equal(0, await CountAsync(h, "account_audit where event = 'tool.card'"));
        Assert.Equal("card_used", (await CardAsync(h, "card-0001", arguments: "{\"title\":\"y\"}")).Code);
        // nothing runs before the person's own Allow; the statement then has no via
        Assert.Equal("approval_not_usable", (await h.StatementAsync(proposal: id)).Code);
        await member.PostAsync("/approvals/" + id, false, ("do", "once"), ("fingerprint", await h.FingerprintOfAsync(id)));
        var claims = ToolsHost.Claims((await h.StatementAsync(proposal: id)).Text("statement")!);
        Assert.False(claims.TryGetProperty("via", out _));

        // switched on again: the next press is approved at once, as before
        Assert.Equal(HttpStatusCode.SeeOther, (await member.PostAsync(CardPage, false, ("cards", "1"))).Status);
        Assert.Equal("approved", (await CardAsync(h, "card-0002", arguments: "{\"title\":\"z\"}")).Text("state"));
    }

    [Fact]
    public async Task Cards_are_approved_at_once_when_the_switch_is_on_or_was_never_set()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        Assert.Equal(0, await CountAsync(h, "user_settings where key = 'tools.cards'"));
        Assert.Equal("approved", (await CardAsync(h, "card-0001")).Text("state"));
        var member = await h.PersonAsync(OldInstall.MemberId);
        await member.PostAsync(CardPage, false, ("cards", "1"));
        Assert.Equal("true", await h.Data.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'tools.cards'", OldInstall.MemberId));
        Assert.Equal("approved", (await CardAsync(h, "card-0002", arguments: "{\"title\":\"y\"}")).Text("state"));
    }

    [Fact]
    public async Task The_switch_is_the_persons_own_one_persons_off_does_not_touch_another_and_save_changes_only_the_callers_row()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        // the owner of the centre switches cards off; the member's cards stay on
        var owner = await h.PersonAsync(OldInstall.OwnerId);
        Assert.Equal(HttpStatusCode.SeeOther, (await owner.PostAsync(CardPage, false)).Status);
        Assert.Equal(1, await CountAsync(h, "user_settings where key = 'tools.cards'"));
        Assert.Equal(OldInstall.OwnerId, await h.Data.ScalarAsync<Guid>("select user_id from user_settings where key = 'tools.cards'"));
        Assert.Equal("approved", (await CardAsync(h, "card-0001")).Text("state"));
        // and the owner's own client is covered by the owner's switch
        await h.ClientAsync("propose", ToolsHost.ClientB);
        await h.Data.ExecAsync("update tool_clients set user_id = $1 where via_client = $2", OldInstall.OwnerId, ToolsHost.ClientB);
        Assert.Equal("waiting", (await CardAsync(h, "card-0001", sub: OldInstall.OwnerSub, client: ToolsHost.ClientB)).Text("state"));
        // a form cannot name another person: the field is the switch, nothing else
        await (await h.PersonAsync(OldInstall.MemberId)).PostAsync(CardPage, false, ("cards", "1"), ("user_id", OldInstall.OwnerId.ToString()), ("key", "lang"));
        Assert.Equal("false", await h.Data.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = 'tools.cards'", OldInstall.OwnerId));
        Assert.Equal(0, await CountAsync(h, "user_settings where key = 'lang'"));
    }

    [Fact]
    public async Task The_page_shows_the_switch_and_the_link_to_the_base_page()
    {
        await using var h = await ToolsHost.StartAsync();
        var member = await h.PersonAsync(OldInstall.MemberId);
        var html = await member.HtmlAsync(CardPage);
        Assert.Contains("Confirm AI suggestion cards at once", html);
        Assert.Contains("name=\"cards\"", html);
        Assert.Contains("href=\"/settings/ai\"", html);
    }

    private const string CardPage = "/settings/ai-julos";

    private static string TextFile(string lang)
    {
        var dir = AppContext.BaseDirectory;
        while (dir is not null && !File.Exists(Path.Combine(dir, "src", "JulOS", "Texts", lang + ".txt"))) dir = Path.GetDirectoryName(dir);
        return Path.Combine(dir!, "src", "JulOS", "Texts", lang + ".txt");
    }
}
