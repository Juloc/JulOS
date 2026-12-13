using System.Net;
using Base.Data;
using JulOS.Tests.Import;
using JulOS.Tests.Tools;

namespace JulOS.Tests.Links;

/// <summary>
/// The tools of a linked app (step 4, S2, decision 32): its address and the id a chat statement names come from the link, so the owner enters nothing by hand; ending the link ends the yes for its chats. An app with no live link with the right <c>tools</c> is no target at all (decision 106: no entry by hand).
/// </summary>
public class LinkedToolsTests
{
    private const string Chat = "chat-aaaa-0001";

    private static async Task<(ToolsHost Tools, string Key, Guid OidcId)> LinkedAsync(LinksHost h)
    {
        var answer = await h.ConnectAsync("signin,tools");
        var oidc = await h.ScalarAsync<Guid>("select oidc_app_id from app_links");
        await h.Centre.Data.ExecAsync("insert into oidc_roles (app_id, user_id, role) values ($1, $2, 'member')", CancellationToken.None, oidc, OldInstall.MemberId);
        // the link alone makes the app reachable for the AI app
        var tools = await ToolsHost.OverAsync(h.Centre, oidc, LinksHost.TodoOrigin, "ignored", link: false);
        return (tools, answer.GetProperty("key").GetString()!, oidc);
    }

    [Fact]
    public async Task A_linked_app_is_reached_by_its_link_with_no_entry_by_hand_and_the_statement_names_its_client_id()
    {
        await using var h = await LinksHost.StartAsync();
        var (t, _, _) = await LinkedAsync(h);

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

        // a second request waits and an approval of a third has not been used yet: both end with the link, and so does the level
        var waiting = ToolsHost.ProposalOf(await t.ProposeAsync("save_item", "{\"title\":\"w\"}"));
        var approved = ToolsHost.ProposalOf(await t.ProposeAsync("save_item", "{\"title\":\"a\"}"));
        await person.PostAsync("/approvals/" + approved, false, ("do", "once"), ("fingerprint", await t.FingerprintOfAsync(approved)));
        Assert.Equal("approved", await t.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", approved));

        Assert.Equal(HttpStatusCode.NoContent, await h.UnlinkAsync(key));
        Assert.Equal(1, await t.Data.ScalarAsync<long>("select count(*) from tool_chat_grants where ended_by = 'unlink'"));
        Assert.Equal(HttpStatusCode.NotFound, (await t.StatementAsync(chat: Chat)).Status);
        Assert.Equal(0, await t.Data.ScalarAsync<long>("select count(*) from tool_client_apps"));          // no level is left to come back with a new link
        Assert.Equal(0, await t.Data.ScalarAsync<long>("select count(*) from tool_proposals where state in ('waiting', 'approved')"));
        Assert.Equal("unlinked", await t.Data.ScalarAsync<string>("select result_code from tool_proposals where id = $1", waiting));
        Assert.Equal("unlinked", await t.Data.ScalarAsync<string>("select result_code from tool_proposals where id = $1", approved));
        Assert.Null(await t.Data.ScalarAsync<byte[]?>("select args_sealed from tool_proposals where id = $1", waiting));
        Assert.Contains("Link of the app ended", await person.HtmlAsync("/approvals/chats"));          // the badge has its words (TOOLS-07)
    }

    [Fact]
    public async Task An_app_with_no_live_link_with_the_right_tools_is_not_a_target_and_the_page_of_the_old_entry_is_gone()
    {
        await using var h = await LinksHost.StartAsync();
        var (t, key, oidc) = await LinkedAsync(h);
        const string sql = "select count(*) from (" + JulOS.Tools.ToolStore.TargetsSql + ") g where g.app_id = $1";
        Assert.Equal(1, await t.Data.ScalarAsync<long>(sql, oidc));

        // an app nobody linked (the app of the old install, with no key): no entry by hand can make it a target
        Assert.Equal(0, await t.Data.ScalarAsync<long>(sql, OldInstall.AppId));
        var owner = await t.PersonAsync(OldInstall.OwnerId);
        Assert.Equal(HttpStatusCode.NotFound, (await owner.PostAsync($"/centre/tools/apps/{oidc}", true, ("origin", "https://elsewhere.example.com"), ("tool_app", "other"))).Status);
        Assert.Equal(0, await t.Data.ScalarAsync<long>("select count(*) from pg_class where relname = 'tool_apps'"));
        Assert.Contains("Not linked", await owner.HtmlAsync("/centre/tools"));

        // a link without the right tools is no target
        await t.Data.ExecAsync("update connected_apps set scopes = array['signin'] where key_hash is not null and lower(origin) = lower($1)", LinksHost.TodoOrigin);
        Assert.Equal(0, await t.Data.ScalarAsync<long>(sql, oidc));
        await t.Data.ExecAsync("update connected_apps set scopes = array['signin', 'tools'] where lower(origin) = lower($1)", LinksHost.TodoOrigin);
        Assert.Equal(1, await t.Data.ScalarAsync<long>(sql, oidc));

        // a revoked link is no target (the key is taken back)
        Assert.Equal(HttpStatusCode.NoContent, await h.UnlinkAsync(key));
        Assert.Equal(0, await t.Data.ScalarAsync<long>(sql, oidc));
    }
}
