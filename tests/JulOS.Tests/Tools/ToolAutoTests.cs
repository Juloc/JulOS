using System.Net;
using JulOS.Tests.Import;
using JulOS.Tools;

namespace JulOS.Tests.Tools;

/// <summary>The automatic mode of a client (decision 139): after one tap it works like Claude Code's auto mode in every app of the person, with dangerous steps still waiting for the person's yes.</summary>
public class ToolAutoTests
{
    private static async Task<Guid> NewClientAsync(ToolsHost h, string via = ToolsHost.ClientA)
    {
        await h.StatementAsync(client: via);                                     // the first call makes the client; it has no level and is refused
        return await h.Data.ScalarAsync<Guid>("select id from tool_clients where via_client = $1", via);
    }

    private static Task AutoAsync(ToolsHost h, bool on, string via = ToolsHost.ClientA) => h.Data.ExecAsync("update tool_clients set auto = $2 where via_client = $1", via, on);

    private static Task SetRowAsync(ToolsHost h, Guid client, string level) =>
        h.Data.ExecAsync("insert into tool_client_apps (client_id, app_id, level) values ($1, $2, $3) on conflict (client_id, app_id) do update set level = excluded.level", client, h.AppId, level);

    [Fact]
    public async Task A_new_client_is_not_automatic_and_is_refused_until_the_person_taps()
    {
        await using var h = await ToolsHost.StartAsync();
        var client = await NewClientAsync(h);
        Assert.False(await h.Data.ScalarAsync<bool>("select auto from tool_clients"));
        Assert.Equal(HttpStatusCode.Forbidden, (await h.StatementAsync()).Status);
        Assert.Equal("not_permitted", (await h.StatementAsync()).Code);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.ProposeAsync()).Status);
        var person = await h.PersonAsync(OldInstall.MemberId);
        var page = await person.HtmlAsync("/approvals/clients");
        Assert.Contains("Allow in all apps", page);
        Assert.Contains("Reads and normal changes then run, dangerous ones wait for your yes", page);
        Assert.DoesNotContain("Automatic: reads and normal changes run", page);
        Assert.DoesNotContain("Turn automatic off", page);
        Assert.NotEqual(Guid.Empty, client);
    }

    [Fact]
    public async Task A_tool_that_goes_out_is_not_automatic_and_runs_on_the_approval_of_its_values_only()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        await AutoAsync(h, true);
        async Task<string?> ModeAsync(bool goesOut, Guid? proposal = null)
        {
            var body = $$"""{"sub":"{{OldInstall.MemberSub}}","app":"{{h.AppAddress}}","kind":"agent","tool":"save_item","arguments":{"title":"x"},"outside":false,"chat":"chat-1","goesOut":{{(goesOut ? "true" : "false")}}{{(proposal is { } p ? $",\"proposal\":\"{p}\"" : "")}}}""";
            var answer = await h.SendAsync(HttpMethod.Post, ToolPaths.Statement, body, ToolsHost.ClientA);
            Assert.Equal(HttpStatusCode.OK, answer.Status);
            return answer.Text("mode");
        }
        Assert.Equal("chat", await ModeAsync(goesOut: false));
        Assert.Equal("read", await ModeAsync(goesOut: true));                    // the app refuses it in this mode, so the AI app has to ask
        var asked = await h.ProposeAsync();
        var id = Guid.Parse(asked.Text("proposal")!);
        await h.Data.ExecAsync("update tool_proposals set state = 'approved', decided_at = now(), usable_until = now() + interval '5 minutes' where id = $1", id);
        Assert.Equal("approved", await ModeAsync(goesOut: true, id));
        Assert.Equal("read", await ModeAsync(goesOut: true));                    // used once
    }

    [Fact]
    public async Task A_request_that_goes_out_gets_a_sheet_without_a_yes_for_the_chat_and_a_card_is_no_yes_for_it()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        string Body(string extra) => $$"""{"sub":"{{OldInstall.MemberSub}}","app":"{{h.AppAddress}}","tool":"save_item","title":"Add an entry","danger":"routine","arguments":{"title":"x"},"chat":"chat-1",{{extra}}}""";
        // a mark that is no true or false is refused, never read as "stays inside"
        Assert.Equal(HttpStatusCode.BadRequest, (await h.SendAsync(HttpMethod.Post, ToolPaths.Statement, Body("\"kind\":\"agent\",\"goesOut\":\"true\""))).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.SendAsync(HttpMethod.Post, ToolPaths.Proposals, Body("\"kind\":\"agent\",\"goesOut\":1"))).Status);

        // the press of a card waits for the sheet
        var card = $"\"kind\":\"card\",\"card\":{{\"id\":\"card-0001\",\"confirmedAt\":\"{h.Clock.GetUtcNow():O}\"}},\"goesOut\":true,\"reason\":\"read from: Mail\"";
        var made = await h.SendAsync(HttpMethod.Post, ToolPaths.Proposals, Body(card));
        Assert.Equal("waiting", made.Text("state"));
        var id = Guid.Parse(made.Text("proposal")!);

        var person = await h.PersonAsync(OldInstall.MemberId);
        var html = await person.HtmlAsync("/approvals/" + id);
        Assert.Contains("The AI app says:", html);
        Assert.DoesNotContain("value=\"chat\"", html);
        await person.PostAsync("/approvals/" + id, false, ("do", "chat"), ("fingerprint", await h.FingerprintOfAsync(id)));
        Assert.Equal("waiting", await h.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", id));

        // a card's yes given before the mark was known runs nothing, and asking again puts a new request on the sheet
        await h.Data.ExecAsync("update tool_proposals set state = 'approved', card = true, decided_at = now(), usable_until = now() + interval '5 minutes' where id = $1", id);
        Assert.Equal(HttpStatusCode.Conflict, (await h.SendAsync(HttpMethod.Post, ToolPaths.Statement, Body($"\"kind\":\"agent\",\"goesOut\":true,\"proposal\":\"{id}\""))).Status);
        var again = await h.SendAsync(HttpMethod.Post, ToolPaths.Proposals, Body("\"kind\":\"agent\",\"goesOut\":true"));
        Assert.Equal("waiting", again.Text("state"));
        Assert.NotEqual(id.ToString(), again.Text("proposal"));
    }

    [Fact]
    public async Task One_plain_tap_with_no_Really_makes_the_client_automatic_once_and_the_page_shows_propose_and_the_line()
    {
        await using var h = await ToolsHost.StartAsync();
        var client = await NewClientAsync(h);
        var person = await h.PersonAsync(OldInstall.MemberId);
        Assert.False(await h.Data.ScalarAsync<bool>("select auto from tool_clients"));
        var tapped = await person.PostAsync("/approvals/clients", false, ("do", "auto"), ("client", client.ToString()));          // no press of a "Really?", no passkey (the owner, 19 Dec)
        Assert.False(ReallyKit.IsReally(tapped.Status, tapped.Html));
        Assert.Equal(HttpStatusCode.SeeOther, tapped.Status);
        Assert.True(await h.Data.ScalarAsync<bool>("select auto from tool_clients"));
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from account_audit where event = 'tool.client.auto'"));
        // a second tap does not give more
        var again = await person.PostAsync("/approvals/clients", true, ("do", "auto"), ("client", client.ToString()));
        Assert.NotEqual(HttpStatusCode.SeeOther, again.Status);

        var page = await person.HtmlAsync("/approvals/clients");
        Assert.Contains("Automatic: reads and normal changes run, dangerous ones wait for your yes", page);
        Assert.Contains("Turn automatic off", page);
        Assert.DoesNotContain("Allow in all apps", page);
        Assert.Contains("All other apps", page);                                                 // the effective level (propose), with no row stored

        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_client_apps"));
    }

    [Fact]
    public async Task An_automatic_client_with_no_rows_gets_a_chat_statement_for_a_routine_tool_with_a_short_end_and_the_chat_it_sent()
    {
        await using var h = await ToolsHost.StartAsync();
        await NewClientAsync(h);
        await AutoAsync(h, true);
        var answer = await h.StatementAsync("save_item", "{\"title\":\"x\"}", chat: "chat-auto-1");
        Assert.Equal(HttpStatusCode.OK, answer.Status);
        Assert.Equal("chat", answer.Text("mode"));
        var claims = ToolsHost.Claims(answer.Text("statement")!);
        Assert.Equal("chat-auto-1", claims.GetProperty("chat").GetString());
        Assert.Equal(ToolsHost.ToolApp, claims.GetProperty("app").GetString());
        var life = claims.GetProperty("cex").GetInt64() - claims.GetProperty("iat").GetInt64();
        Assert.InRange(life, 14 * 60, 15 * 60 + 5);
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants"));          // no stored yes
        Assert.Equal("stmt:chat:auto", await h.Data.ScalarAsync<string>("select result from tool_audit order by id desc limit 1"));

        // no chat sent: the chat is "auto"; a method stays a read
        var noChat = await h.StatementAsync("save_item", "{\"title\":\"y\"}");
        Assert.Equal("chat", noChat.Text("mode"));
        Assert.Equal("auto", ToolsHost.Claims(noChat.Text("statement")!).GetProperty("chat").GetString());
        Assert.Equal("read", (await h.StatementAsync("tools/list", "{}")).Text("mode"));
    }

    [Fact]
    public async Task A_dangerous_call_of_an_automatic_client_is_proposed_and_approved_by_the_person_and_then_signed_as_approved()
    {
        await using var h = await ToolsHost.StartAsync();
        await NewClientAsync(h);
        await AutoAsync(h, true);
        var made = await h.ProposeAsync("delete_all", "{\"title\":\"x\"}", "dangerous", "chat-auto-2");
        Assert.True(made.Status is HttpStatusCode.Created or HttpStatusCode.OK, made.Raw);
        var id = ToolsHost.ProposalOf(made);
        var person = await h.PersonAsync(OldInstall.MemberId);
        var done = await person.PostAsync("/approvals/" + id, true, ("do", "once"), ("fingerprint", await h.FingerprintOfAsync(id)));
        Assert.Equal(HttpStatusCode.SeeOther, done.Status);
        Assert.Equal("approved", await h.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", id));
        var statement = await h.StatementAsync("delete_all", "{\"title\":\"x\"}", chat: "chat-auto-2", proposal: id);
        Assert.Equal(HttpStatusCode.OK, statement.Status);
        Assert.Equal("approved", statement.Text("mode"));
        // the approval was used once: the same call without it is only a chat statement again (the app's gate then refuses a dangerous tool with approval_needed)
        Assert.Equal("chat", (await h.StatementAsync("delete_all", "{\"title\":\"x\"}", chat: "chat-auto-2")).Text("mode"));
    }

    [Fact]
    public async Task An_explicit_none_or_read_in_one_app_wins_over_automatic()
    {
        await using var h = await ToolsHost.StartAsync();
        var client = await NewClientAsync(h);
        await AutoAsync(h, true);
        await SetRowAsync(h, client, "none");
        var refused = await h.StatementAsync();
        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        Assert.Equal("not_permitted", refused.Code);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.ProposeAsync()).Status);
        await SetRowAsync(h, client, "read");
        var read = await h.StatementAsync();
        Assert.Equal("read", read.Text("mode"));
        Assert.Equal(HttpStatusCode.Forbidden, (await h.ProposeAsync()).Status);
        await SetRowAsync(h, client, "propose");
        Assert.Equal("chat", (await h.StatementAsync()).Text("mode"));
    }

    [Fact]
    public async Task A_client_that_is_not_automatic_behaves_as_before()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");                                           // a level of its own, auto false
        Assert.Equal("read", (await h.StatementAsync()).Text("mode"));            // an outside agent that is not trusted is never freed
        Assert.Equal("read", (await h.StatementAsync("save_item", "{\"title\":\"x\"}", chat: "chat-x")).Text("mode"));
        await h.SetLevelAsync("none");
        Assert.Equal(HttpStatusCode.Forbidden, (await h.StatementAsync()).Status);
    }

    [Fact]
    public async Task Lowering_an_automatic_client_to_none_stores_none_and_it_stays_none_and_a_manual_one_loses_its_row()
    {
        await using var h = await ToolsHost.StartAsync();
        var client = await NewClientAsync(h);
        await AutoAsync(h, true);
        var person = await h.PersonAsync(OldInstall.MemberId);
        var (id, _) = (ToolsHost.ProposalOf(await h.ProposeAsync(chat: "chat-1")), 0);
        var down = await person.PostAsync("/approvals/clients", false, ("do", "level"), ("client", client.ToString()), ("app", h.AppId.ToString()), ("level", "none"));
        Assert.Equal(HttpStatusCode.SeeOther, down.Status);
        Assert.Equal("none", await h.Data.ScalarAsync<string>("select level from tool_client_apps"));
        Assert.Equal("cancelled", await h.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", id));
        Assert.Equal("not_permitted", (await h.StatementAsync()).Code);
        var page = await person.HtmlAsync("/approvals/clients");
        Assert.Contains("No access", page);
        Assert.Contains("All other apps", page);

        // raising it again is more rights: asks Really? and stores the level
        var up = await person.PostAsync("/approvals/clients", true, ("do", "level"), ("client", client.ToString()), ("app", h.AppId.ToString()), ("level", "propose"));
        Assert.Equal(HttpStatusCode.SeeOther, up.Status);
        Assert.Equal("propose", await h.Data.ScalarAsync<string>("select level from tool_client_apps"));

        // a client that is not automatic: none takes the row away, as before
        await AutoAsync(h, false);
        await person.PostAsync("/approvals/clients", false, ("do", "level"), ("client", client.ToString()), ("app", h.AppId.ToString()), ("level", "none"));
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_client_apps"));
    }

    [Fact]
    public async Task Turning_automatic_off_needs_no_Really_and_ends_what_waited_and_the_yes_for_a_chat()
    {
        await using var h = await ToolsHost.StartAsync();
        var client = await NewClientAsync(h);
        await AutoAsync(h, true);
        var made = await h.ProposeAsync(chat: "chat-off");
        var id = ToolsHost.ProposalOf(made);
        var person = await h.PersonAsync(OldInstall.MemberId);
        await person.PostAsync("/approvals/" + id, false, ("do", "chat"), ("fingerprint", await h.FingerprintOfAsync(id)));
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants where ended_at is null"));
        var open = ToolsHost.ProposalOf(await h.ProposeAsync("other_item", "{\"title\":\"z\"}", "routine", "chat-off"));

        var off = await person.PostAsync("/approvals/clients", false, ("do", "auto_off"), ("client", client.ToString()));
        Assert.Equal(HttpStatusCode.SeeOther, off.Status);
        Assert.False(await h.Data.ScalarAsync<bool>("select auto from tool_clients"));
        Assert.Equal("cancelled", await h.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", open));
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants where ended_at is null"));
        Assert.Equal("not_permitted", (await h.StatementAsync()).Code);
        // off again: nothing to turn off
        Assert.NotEqual(HttpStatusCode.SeeOther, (await person.PostAsync("/approvals/clients", false, ("do", "auto_off"), ("client", client.ToString()))).Status);
        // another person's client is not there
        var other = await h.PersonAsync(OldInstall.OwnerId);
        Assert.NotEqual(HttpStatusCode.SeeOther, (await other.PostAsync("/approvals/clients", true, ("do", "auto"), ("client", client.ToString()))).Status);
        Assert.False(await h.Data.ScalarAsync<bool>("select auto from tool_clients"));
    }

    [Fact]
    public async Task The_migration_leaves_every_client_not_automatic_and_allows_the_level_none()
    {
        await using var h = await ToolsHost.StartAsync();
        var client = await NewClientAsync(h);
        Assert.False(await h.Data.ScalarAsync<bool>("select auto from tool_clients"));
        await SetRowAsync(h, client, "none");
        Assert.Equal("none", await h.Data.ScalarAsync<string>("select level from tool_client_apps"));
        await Assert.ThrowsAnyAsync<Exception>(() => SetRowAsync(h, client, "admin"));
    }
}
