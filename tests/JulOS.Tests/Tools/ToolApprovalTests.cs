using System.Net;
using JulOS.Tests.Import;
using JulOS.Tools;

namespace JulOS.Tests.Tools;

/// <summary>The approvals (decisions 22 to 27): a proposal over the door, the person's three choices on its sheet, what each one lets the statement door sign, and what a dangerous request needs.</summary>
public class ToolApprovalTests
{
    private static string Form(string html, string name) => System.Text.RegularExpressions.Regex.Match(html, $"name=\"{name}\" value=\"([^\"]*)\"").Groups[1].Value;

    /// <summary>A proposal of the member's client, routine unless told, with the sheet's fingerprint.</summary>
    private static async Task<(Guid Id, string Fingerprint)> ProposedAsync(ToolsHost h, string danger = "routine", string? chat = null, string tool = "save_item", string arguments = "{\"title\":\"x\"}", string? client = ToolsHost.ClientA)
    {
        var made = await h.ProposeAsync(tool, arguments, danger, chat, client: client);
        Assert.True(made.Status is HttpStatusCode.Created or HttpStatusCode.OK, made.Raw);
        var id = ToolsHost.ProposalOf(made);
        return (id, await h.FingerprintOfAsync(id));
    }

    [Fact]
    public async Task A_proposal_waits_for_the_person_and_the_same_one_again_is_the_same_row()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var first = await h.ProposeAsync();
        Assert.Equal(HttpStatusCode.Created, first.Status);
        Assert.Equal("waiting", first.Text("state"));
        Assert.False(first.Body.TryGetProperty("notified", out _));          // the answer says nothing about the notice: the door cannot know what the notifier does (TOOLS-09)
        var again = await h.ProposeAsync();
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.Equal(first.Text("proposal"), again.Text("proposal"));
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from tool_proposals"));
        // other arguments are another request
        Assert.Equal(HttpStatusCode.Created, (await h.ProposeAsync(arguments: "{\"title\":\"y\"}")).Status);
        // the state is read by the client that asked, and by no other
        var id = ToolsHost.ProposalOf(first);
        var state = await h.SendAsync(HttpMethod.Get, ToolPaths.Prefix + "/proposals/" + id);
        Assert.Equal(HttpStatusCode.OK, state.Status);
        Assert.Equal("waiting", state.Text("state"));
        await h.StatementAsync(client: ToolsHost.ClientB);          // makes the other client (it has no level)
        Assert.Equal(HttpStatusCode.NotFound, (await h.SendAsync(HttpMethod.Get, ToolPaths.Prefix + "/proposals/" + id, client: ToolsHost.ClientB)).Status);
    }

    [Fact]
    public async Task Asking_again_as_dangerous_makes_the_waiting_request_dangerous_and_a_later_routine_ask_never_lowers_it()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var first = await h.ProposeAsync(danger: "routine");
        var id = ToolsHost.ProposalOf(first);
        Assert.Equal("routine", await h.Data.ScalarAsync<string>("select danger from tool_proposals where id = $1", id));
        var again = await h.ProposeAsync(danger: "dangerous");
        Assert.Equal(HttpStatusCode.OK, again.Status);
        Assert.Equal(id, ToolsHost.ProposalOf(again));
        Assert.Equal("dangerous", await h.Data.ScalarAsync<string>("select danger from tool_proposals where id = $1", id));
        await h.ProposeAsync(danger: "routine");
        Assert.Equal("dangerous", await h.Data.ScalarAsync<string>("select danger from tool_proposals where id = $1", id));
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from tool_proposals"));
    }

    [Fact]
    public async Task Asking_again_from_another_chat_moves_the_request_to_the_chat_that_waits_now()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var id = ToolsHost.ProposalOf(await h.ProposeAsync(chat: "chat-a"));
        Assert.Equal(id, ToolsHost.ProposalOf(await h.ProposeAsync(chat: "chat-b")));
        Assert.Equal("chat-b", await h.Data.ScalarAsync<string>("select chat from tool_proposals where id = $1", id));
        var person = await h.PersonAsync(OldInstall.MemberId);
        await person.PostAsync("/approvals/" + id, false, ("do", "chat"), ("fingerprint", await h.FingerprintOfAsync(id)));
        Assert.Equal("chat-b", await h.Data.ScalarAsync<string>("select chat from tool_chat_grants"));          // the yes is for the chat that asked last, not the first
    }

    [Fact]
    public async Task A_routine_yes_does_not_cover_the_same_values_asked_again_as_dangerous()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var (id, fingerprint) = await ProposedAsync(h);
        var person = await h.PersonAsync(OldInstall.MemberId);
        await person.PostAsync("/approvals/" + id, false, ("do", "once"), ("fingerprint", fingerprint));
        Assert.Equal("approved", await h.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", id));
        var again = await h.ProposeAsync(danger: "dangerous");
        Assert.Equal(HttpStatusCode.Created, again.Status);                                                  // a new request, not the old one
        Assert.NotEqual(id, ToolsHost.ProposalOf(again));
        Assert.Equal("cancelled", await h.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", id));
        Assert.Equal("danger_changed", await h.Data.ScalarAsync<string>("select result_code from tool_proposals where id = $1", id));
        Assert.Equal("approval_not_usable", (await h.StatementAsync(proposal: id)).Code);
        Assert.Equal("waiting", (await h.SendAsync(HttpMethod.Get, ToolPaths.Prefix + "/proposals/" + ToolsHost.ProposalOf(again))).Text("state"));
    }

    [Fact]
    public async Task A_client_that_may_only_read_cannot_ask_and_the_values_are_never_in_the_list()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("read");
        var refused = await h.ProposeAsync();
        Assert.Equal(HttpStatusCode.Forbidden, refused.Status);
        await h.SetLevelAsync("propose");
        await h.ProposeAsync(arguments: "{\"title\":\"a secret title\"}");
        var person = await h.PersonAsync(OldInstall.MemberId);
        var list = await person.HtmlAsync("/approvals");
        Assert.Contains("/approvals/", list);
        Assert.DoesNotContain("a secret title", list);                           // the list shows names, never a value
        var id = await h.Data.ScalarAsync<Guid>("select id from tool_proposals limit 1");
        Assert.Contains("a secret title", await person.HtmlAsync("/approvals/" + id));          // the sheet shows the values exactly
        Assert.NotNull(await h.Data.ScalarAsync<byte[]>("select args_sealed from tool_proposals where id = $1", id));
        Assert.DoesNotContain("a secret title", await h.Data.ScalarAsync<string>("select coalesce(preview, '') || coalesce(reason, '') || coalesce(title, '') from tool_proposals where id = $1", id));
    }

    [Fact]
    public async Task Allow_once_makes_one_statement_in_the_mode_approved_for_exactly_these_values()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var (id, fingerprint) = await ProposedAsync(h);
        var person = await h.PersonAsync(OldInstall.MemberId);
        var sheet = await person.HtmlAsync("/approvals/" + id);
        Assert.Contains("value=\"once\"", sheet);
        Assert.Contains("value=\"deny\"", sheet);
        Assert.DoesNotContain("value=\"chat\"", sheet);                          // no chat in the request: no button "Für diesen Chat"
        Assert.Equal(fingerprint, Form(sheet, "fingerprint"));

        // the values changed since the person looked: the button carries the old fingerprint, nothing is allowed
        var stale = await person.PostAsync("/approvals/" + id, false, ("do", "once"), ("fingerprint", new string('A', 43)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, stale.Status);
        Assert.Equal("waiting", await h.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", id));

        var allowed = await person.PostAsync("/approvals/" + id, false, ("do", "once"), ("fingerprint", fingerprint));
        Assert.Equal(HttpStatusCode.SeeOther, allowed.Status);
        Assert.Equal("approved", (await h.SendAsync(HttpMethod.Get, ToolPaths.Prefix + "/proposals/" + id)).Text("state"));

        // other arguments are not the ones the person allowed (the fingerprint is checked), and the approval is still there afterwards
        Assert.Equal("approval_not_usable", (await h.StatementAsync(arguments: "{\"title\":\"other\"}", proposal: id)).Code);
        Assert.Equal("approval_not_usable", (await h.StatementAsync(tool: "other_tool", proposal: id)).Code);
        var statement = await h.StatementAsync(proposal: id);
        Assert.Equal("approved", statement.Text("mode"));
        var claims = ToolsHost.Claims(statement.Text("statement")!);
        Assert.Equal(ToolsHost.Fingerprint("{\"title\":\"x\"}"), claims.GetProperty("args").GetString());
        Assert.False(claims.TryGetProperty("chat", out _) || claims.TryGetProperty("cex", out _));
        Assert.False(claims.TryGetProperty("stp", out _));
        Assert.Equal("approval_not_usable", (await h.StatementAsync(proposal: id)).Code);          // once
    }

    [Fact]
    public async Task An_approval_that_is_not_used_within_five_minutes_is_gone()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var (id, fingerprint) = await ProposedAsync(h);
        var person = await h.PersonAsync(OldInstall.MemberId);
        await person.PostAsync("/approvals/" + id, false, ("do", "once"), ("fingerprint", fingerprint));
        h.Clock.Advance(TimeSpan.FromMinutes(6));
        Assert.Equal("approval_not_usable", (await h.StatementAsync(proposal: id)).Code);
    }

    [Fact]
    public async Task Deny_ends_the_request_and_deny_and_stop_also_takes_the_access_back()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var (id, fingerprint) = await ProposedAsync(h);
        var (other, _) = await ProposedAsync(h, tool: "second_tool");
        var person = await h.PersonAsync(OldInstall.MemberId);
        Assert.Equal(HttpStatusCode.SeeOther, (await person.PostAsync("/approvals/" + id, false, ("do", "deny"), ("fingerprint", fingerprint))).Status);
        Assert.Equal("denied", await h.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", id));
        Assert.Null(await h.Data.ScalarAsync<byte[]?>("select args_sealed from tool_proposals where id = $1", id));          // the values are wiped
        var stop = await person.PostAsync("/approvals/" + other, false, ("do", "stop"), ("fingerprint", await h.FingerprintOfAsync(other)));
        Assert.Equal(HttpStatusCode.SeeOther, stop.Status);
        Assert.Equal("read", await h.Data.ScalarAsync<string>("select level from tool_client_apps"));
        Assert.Equal(HttpStatusCode.Forbidden, (await h.ProposeAsync()).Status);
    }

    [Fact]
    public async Task An_allowed_request_that_was_not_used_can_still_be_denied_from_its_sheet()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var (id, fingerprint) = await ProposedAsync(h);
        var person = await h.PersonAsync(OldInstall.MemberId);
        await person.PostAsync("/approvals/" + id, false, ("do", "once"), ("fingerprint", fingerprint));
        var sheet = await person.HtmlAsync("/approvals/" + id);
        Assert.Contains("value=\"deny\"", sheet);
        Assert.DoesNotContain("value=\"once\"", sheet);                         // it is allowed already
        Assert.Contains("x", sheet);                                              // the values are still shown while the yes stands
        Assert.Equal(HttpStatusCode.SeeOther, (await person.PostAsync("/approvals/" + id, false, ("do", "deny"), ("fingerprint", fingerprint))).Status);
        Assert.Equal("denied", await h.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", id));
        Assert.Equal("approval_not_usable", (await h.StatementAsync(proposal: id)).Code);          // the yes is taken back
        Assert.DoesNotContain("value=\"deny\"", await person.HtmlAsync("/approvals/" + id));       // a denied one is read-only
    }

    [Fact]
    public async Task The_sheet_says_what_kind_asks_whether_the_agent_is_gone_and_how_it_ended_and_the_list_shows_the_raw_tool_name()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var (id, fingerprint) = await ProposedAsync(h);
        var person = await h.PersonAsync(OldInstall.MemberId);
        var sheet = await person.HtmlAsync("/approvals/" + id);
        Assert.Contains("may have read text from outside", sheet);                                   // an agent
        Assert.DoesNotContain("not waiting any more", sheet);
        // the AI app's own assistant is not told so
        await h.StatementAsync(client: ToolsHost.ClientB, kind: "assistant");
        await h.SetLevelAsync("propose", ToolsHost.ClientB);
        var (own, _) = await ProposedAsync(h, tool: "other_tool", client: ToolsHost.ClientB);
        await h.ProposeAsync("other_tool", "{\"title\":\"x\"}", "routine", null, "assistant", null, ToolsHost.ClientB);
        Assert.DoesNotContain("may have read text from outside", await person.HtmlAsync("/approvals/" + own));

        // the agent stops waiting
        Assert.Equal(HttpStatusCode.NoContent, (await h.SendAsync(HttpMethod.Post, ToolPaths.Prefix + "/proposals/" + id + "/gone", "{}")).Status);
        Assert.Contains("not waiting any more", await person.HtmlAsync("/approvals/" + id));
        // allowed, used and ended with a code
        await person.PostAsync("/approvals/" + id, false, ("do", "once"), ("fingerprint", fingerprint));
        Assert.Equal("approved", (await h.StatementAsync(proposal: id)).Text("mode") is "approved" ? "approved" : "other");
        Assert.Equal(HttpStatusCode.NoContent, (await h.SendAsync(HttpMethod.Post, ToolPaths.Prefix + "/proposals/" + id + "/end", "{\"code\":\"app_refused\"}")).Status);
        var ended = await person.HtmlAsync("/approvals/" + id);
        Assert.Contains("Result code", ended);
        Assert.Contains("<code>app_refused</code>", ended);
        // the list: the title of the AI app and, beside it, the tool name that really runs
        var list = await person.HtmlAsync("/approvals");
        Assert.Contains("Add an entry", list);
        Assert.Contains("<code>save_item</code>", list);
    }

    [Fact]
    public async Task A_dangerous_request_is_allowed_by_the_button_alone_and_never_for_a_chat()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var (id, fingerprint) = await ProposedAsync(h, danger: "dangerous", chat: "chat-1", tool: "delete_item");
        var person = await h.PersonAsync(OldInstall.MemberId);
        var sheet = await person.HtmlAsync("/approvals/" + id);
        Assert.Contains("value=\"once\"", sheet);
        Assert.DoesNotContain("value=\"chat\"", sheet);                           // a dangerous request has no chat button, even when it comes from a chat
        Assert.DoesNotContain("passkey", sheet, StringComparison.OrdinalIgnoreCase);          // no second factor is announced

        // the service refuses the chat for a dangerous request, whatever the form says
        var chat = await person.PostAsync("/approvals/" + id, false, ("do", "chat"), ("fingerprint", fingerprint));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, chat.Status);
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants"));
        Assert.Equal("waiting", await h.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", id));

        // no proof of the last minutes was given (the post says so): the press is the confirmation
        var allowed = await person.PostAsync("/approvals/" + id, false, ("do", "once"), ("fingerprint", fingerprint));
        Assert.Equal(HttpStatusCode.SeeOther, allowed.Status);
        Assert.Equal("/approvals", allowed.Location);
        Assert.Equal("approved", await h.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", id));
        var statement = await h.StatementAsync(tool: "delete_item", proposal: id);
        Assert.Equal("approved", statement.Text("mode"));
        Assert.False(ToolsHost.Claims(statement.Text("statement")!).TryGetProperty("stp", out _));         // the statement no longer says stp
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants"));
        Assert.Contains("dangerous", await h.Data.ScalarAsync<string>("select string_agg(detail, ' | ') from account_audit where event = 'tool.approve'"));
    }

    [Fact]
    public async Task Another_person_sees_nothing_of_a_request_not_even_an_administrator()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var (id, fingerprint) = await ProposedAsync(h);
        var owner = await h.PersonAsync(OldInstall.OwnerId);
        using (var visit = await owner.GetAsync("/approvals/" + id)) Assert.Equal(HttpStatusCode.NotFound, visit.StatusCode);
        var post = await owner.PostAsync("/approvals/" + id, true, ("do", "once"), ("fingerprint", fingerprint));
        Assert.NotEqual(HttpStatusCode.SeeOther, post.Status);
        Assert.Equal("waiting", await h.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", id));
        Assert.DoesNotContain(id.ToString(), await owner.HtmlAsync("/approvals"));
    }

    [Fact]
    public async Task A_level_up_asks_for_a_proof_and_a_level_down_does_not_and_ends_what_waited()
    {
        await using var h = await ToolsHost.StartAsync();
        var client = await h.ClientAsync("read");
        var person = await h.PersonAsync(OldInstall.MemberId);
        var up = new[] { ("do", "level"), ("client", client.ToString()), ("app", h.AppId.ToString()), ("level", "propose") };
        await person.PostAsync("/approvals/clients", false, up);
        Assert.Equal("read", await h.Data.ScalarAsync<string>("select level from tool_client_apps"));          // no proof: not widened
        Assert.Equal(HttpStatusCode.SeeOther, (await person.PostAsync("/approvals/clients", true, up)).Status);
        Assert.Equal("propose", await h.Data.ScalarAsync<string>("select level from tool_client_apps"));

        var (id, _) = await ProposedAsync(h, chat: "chat-1");
        var down = await person.PostAsync("/approvals/clients", false, ("do", "level"), ("client", client.ToString()), ("app", h.AppId.ToString()), ("level", "read"));
        Assert.Equal(HttpStatusCode.SeeOther, down.Status);
        Assert.Equal("cancelled", await h.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", id));
        // trust is more rights: a proof (the one of the level up above stands for a few minutes, so the window is let pass first)
        h.Clock.Advance(TimeSpan.FromHours(1));
        await person.PostAsync("/approvals/clients", false, ("do", "trust"), ("client", client.ToString()));
        Assert.False(await h.Data.ScalarAsync<bool>("select trusted from tool_clients"));
        await person.PostAsync("/approvals/clients", true, ("do", "trust"), ("client", client.ToString()));
        Assert.True(await h.Data.ScalarAsync<bool>("select trusted from tool_clients"));
        await person.PostAsync("/approvals/clients", false, ("do", "untrust"), ("client", client.ToString()));
        Assert.False(await h.Data.ScalarAsync<bool>("select trusted from tool_clients"));
    }

    [Fact]
    public async Task The_history_of_security_names_the_steps_and_never_a_value()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var (id, fingerprint) = await ProposedAsync(h, chat: "chat-1", arguments: "{\"title\":\"a secret title\"}");
        var person = await h.PersonAsync(OldInstall.MemberId);
        await person.PostAsync("/approvals/" + id, false, ("do", "chat"), ("fingerprint", fingerprint));
        var lines = await h.Data.ScalarAsync<string>("select string_agg(event || ' ' || coalesce(detail, ''), ' | ') from account_audit");
        Assert.Contains("tool.approve", lines);
        Assert.Contains("tool.chat.grant", lines);
        Assert.DoesNotContain("a secret title", lines);
    }
}
