using System.Net;
using Base.Data;
using JulOS.Tests.Import;
using JulOS.Tests.Tools;

namespace JulOS.Tests.Links;

/// <summary>
/// The tools of a linked app (step 4, S2, decision 32): its address and the id a chat statement names come from the link, so the owner enters nothing by hand; ending the link ends the yes for its chats. The row of <c>tool_apps</c> is only for an app nobody linked.
/// </summary>
public class LinkedToolsTests
{
    private const string Chat = "chat-aaaa-0001";

    private static async Task<(ToolsHost Tools, string Key, Guid OidcId)> LinkedAsync(LinksHost h)
    {
        var answer = await h.ConnectAsync("signin,tools");
        var oidc = await h.ScalarAsync<Guid>("select oidc_app_id from app_links");
        await h.Centre.Data.ExecAsync("insert into oidc_roles (app_id, user_id, role) values ($1, $2, 'member')", CancellationToken.None, oidc, OldInstall.MemberId);
        // no row of tool_apps: the link alone makes the app reachable for the AI app
        var tools = await ToolsHost.OverAsync(h.Centre, oidc, LinksHost.TodoOrigin, "ignored", manual: false);
        return (tools, answer.GetProperty("key").GetString()!, oidc);
    }

    [Fact]
    public async Task A_linked_app_is_reached_by_its_link_with_no_entry_by_hand_and_the_statement_names_its_client_id()
    {
        await using var h = await LinksHost.StartAsync();
        var (t, _, _) = await LinkedAsync(h);
        Assert.Equal(0, await t.Data.ScalarAsync<long>("select count(*) from tool_apps"));

        var client = await t.ClientAsync("propose");
        var made = await t.ProposeAsync("save_item", "{\"title\":\"x\"}", "routine", Chat);
        Assert.Equal(HttpStatusCode.Created, made.Status);
        var id = ToolsHost.ProposalOf(made);
        var person = await t.PersonAsync(OldInstall.MemberId);
        var done = await person.PostAsync("/approvals/" + id, false, ("do", "chat"), ("fingerprint", await t.FingerprintOfAsync(id)));
        Assert.Equal(HttpStatusCode.SeeOther, done.Status);

        var statement = await t.StatementAsync(tool: "delete_item", arguments: "{\"id\":7}", chat: Chat);
        Assert.Equal("chat", statement.Text("mode"));
        var claims = ToolsHost.Claims(statement.Text("statement")!);
        Assert.Equal(LinksHost.TodoOrigin, claims.GetProperty("aud").GetString());
        Assert.Equal("todo", claims.GetProperty("app").GetString());          // the id the app gave when it connected
        Assert.NotEqual(Guid.Empty, client);
    }

    [Fact]
    public async Task Ending_the_link_ends_the_yes_for_its_chats_and_the_app_is_not_reachable_any_more()
    {
        await using var h = await LinksHost.StartAsync();
        var (t, key, _) = await LinkedAsync(h);
        await t.ClientAsync("propose");
        var made = await t.ProposeAsync("save_item", "{\"title\":\"x\"}", "routine", Chat);
        var id = ToolsHost.ProposalOf(made);
        var person = await t.PersonAsync(OldInstall.MemberId);
        await person.PostAsync("/approvals/" + id, false, ("do", "chat"), ("fingerprint", await t.FingerprintOfAsync(id)));
        Assert.Equal("chat", (await t.StatementAsync(chat: Chat)).Text("mode"));

        Assert.Equal(HttpStatusCode.NoContent, await h.UnlinkAsync(key));
        Assert.Equal(1, await t.Data.ScalarAsync<long>("select count(*) from tool_chat_grants where ended_by = 'unlink'"));
        Assert.Equal(HttpStatusCode.NotFound, (await t.StatementAsync(chat: Chat)).Status);
    }

    [Fact]
    public async Task The_owner_can_not_overwrite_what_a_link_says_but_still_writes_the_entry_of_an_app_nobody_linked()
    {
        await using var h = await LinksHost.StartAsync();
        var (t, _, oidc) = await LinkedAsync(h);
        var owner = await t.PersonAsync(OldInstall.OwnerId);
        await owner.PostAsync($"/centre/tools/apps/{oidc}", true, ("origin", "https://elsewhere.example.com"), ("tool_app", "other"));
        Assert.Equal(0, await t.Data.ScalarAsync<long>("select count(*) from tool_apps"));

        // the app of the old install is not linked: the stopgap of decision 24 stays for it
        var done = await owner.PostAsync($"/centre/tools/apps/{OldInstall.AppId}", true, ("origin", ToolsHost.AppOrigin), ("tool_app", "todo2"));
        Assert.Equal(HttpStatusCode.SeeOther, done.Status);
        Assert.Equal(1, await t.Data.ScalarAsync<long>("select count(*) from tool_apps where app_id = $1", OldInstall.AppId));
    }
}
