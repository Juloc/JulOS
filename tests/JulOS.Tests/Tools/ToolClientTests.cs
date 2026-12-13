using System.Net;
using Base.Data;
using JulOS.Tests.Import;
using JulOS.Tools;

namespace JulOS.Tests.Tools;

/// <summary>The clients of the AI app: who they belong to when two first calls meet (TOOLS-13), and what the person can do with them (stop, delete) and what the limit does (TOOLS-01).</summary>
public class ToolClientTests
{
    [Fact]
    public async Task A_client_that_another_call_made_a_moment_before_for_another_person_is_a_person_mismatch()
    {
        await using var h = await ToolsHost.StartAsync();
        var caller = new ToolCaller(ToolsHost.AiOrigin, "race-client-1", "Claude Code");
        // call A (the member) has made the client but not committed yet; call B (the owner) takes the same X-Tool-Client and waits at the unique index
        await using var first = await SqlTx.BeginAsync(h.Centre.Data, CancellationToken.None);
        var (ok, refused) = await ToolCallers.ResolveAsync(first, caller, OldInstall.MemberSub, ToolsHost.AppOrigin, "agent", CancellationToken.None);
        Assert.Null(refused);
        Assert.Equal(OldInstall.MemberId, ok!.Client.UserId);
        var second = Task.Run(async () =>
        {
            await using var tx = await SqlTx.BeginAsync(h.Centre.Data, CancellationToken.None);
            var answer = await ToolCallers.ResolveAsync(tx, caller, OldInstall.OwnerSub, ToolsHost.AppOrigin, "agent", CancellationToken.None);
            await tx.CommitAsync(CancellationToken.None);
            return answer;
        });
        await Task.Delay(400);                                                    // the second call is stuck at the insert of the first
        Assert.False(second.IsCompleted);
        await first.CommitAsync(CancellationToken.None);
        var (call, refusal) = await second.WaitAsync(TimeSpan.FromSeconds(20));
        Assert.Null(call);
        Assert.Equal("person_mismatch", refusal!.Code);
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from tool_clients"));
    }

    [Fact]
    public async Task The_AI_app_itself_is_never_a_target_whatever_its_link_says()
    {
        await using var h = await ToolsHost.StartAsync(link: false);
        // the AI app's own link says an address and an id and holds the right tools: it would be a target of the app of the install
        var ai = await h.Data.ScalarAsync<Guid>("select id from connected_apps where lower(origin) = lower($1)", ToolsHost.AiOrigin);
        await h.Data.ExecAsync("insert into app_links (connected_app_id, oidc_app_id, app_id, origin) values ($1, $2, 'ai', $3)", ai, OldInstall.AppId, ToolsHost.AiOrigin);
        const string sql = "select count(*) from (" + ToolStore.TargetsSql + ") g where g.app_id = $1";
        Assert.Equal(0, await h.Data.ScalarAsync<long>(sql, OldInstall.AppId));
        var answer = await h.StatementAsync(app: ToolsHost.AiOrigin);
        Assert.Equal(HttpStatusCode.NotFound, answer.Status);
        Assert.Equal("not_found", answer.Code);
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_clients"));
        // an app that is not the AI app, linked the same way, is a target as before
        await h.LinkAsync(OldInstall.AppId, ToolsHost.AppOrigin, ToolsHost.ToolApp);
        Assert.Equal(1, await h.Data.ScalarAsync<long>(sql, OldInstall.AppId));
    }

    [Fact]
    public async Task A_level_in_an_app_that_is_no_target_any_more_is_shown_and_can_be_lowered_but_not_raised()
    {
        await using var h = await ToolsHost.StartAsync();          // a client can only be made through an app that is a target ...
        var client = await h.ClientAsync("propose");
        await h.Data.ExecAsync("delete from app_links");           // ... and then the app loses its live link (a row left over, as a level can outlive its target): it is no target
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from (" + ToolStore.TargetsSql + ") g"));
        var person = await h.PersonAsync(OldInstall.MemberId);
        var page = await person.HtmlAsync("/approvals/clients");
        Assert.Contains("Ask for changes", page);                                                     // the level is shown although the app is no target

        var lower = await person.PostAsync("/approvals/clients", true, ("do", "level"), ("client", client.ToString()), ("app", h.AppId.ToString()), ("level", "read"));
        Assert.Equal(HttpStatusCode.SeeOther, lower.Status);                                           // propose to read is narrowing: no proof, no target needed
        Assert.Equal("read", await h.Data.ScalarAsync<string>("select level from tool_client_apps"));
        var up = await person.PostAsync("/approvals/clients", true, ("do", "level"), ("client", client.ToString()), ("app", h.AppId.ToString()), ("level", "propose"));
        Assert.NotEqual(HttpStatusCode.SeeOther, up.Status);                                   // more rights only in an app the AI app can reach
        Assert.Equal("read", await h.Data.ScalarAsync<string>("select level from tool_client_apps"));
        Assert.Equal(HttpStatusCode.SeeOther, (await person.PostAsync("/approvals/clients", false, ("do", "level"), ("client", client.ToString()), ("app", h.AppId.ToString()), ("level", "none"))).Status);
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_client_apps"));
    }

    [Fact]
    public async Task Stopping_a_client_refuses_it_ends_what_it_had_open_and_only_its_person_can_do_it()
    {
        await using var h = await ToolsHost.StartAsync();
        var client = await h.ClientAsync("propose");
        var made = await h.ProposeAsync(chat: "chat-1");
        var id = ToolsHost.ProposalOf(made);
        var person = await h.PersonAsync(OldInstall.MemberId);
        await person.PostAsync("/approvals/" + id, false, ("do", "chat"), ("fingerprint", await h.FingerprintOfAsync(id)));          // a yes for the chat is running
        var waiting = ToolsHost.ProposalOf(await h.ProposeAsync(arguments: "{\"title\":\"w\"}"));

        // another person (the owner) cannot stop it
        var owner = await h.PersonAsync(OldInstall.OwnerId);
        await owner.PostAsync("/approvals/clients", false, ("do", "block"), ("client", client.ToString()));
        Assert.True(await h.Data.ScalarAsync<bool>("select active from tool_clients where id = $1", client));

        var stop = await person.PostAsync("/approvals/clients", false, ("do", "block"), ("client", client.ToString()));
        Assert.Equal(HttpStatusCode.SeeOther, stop.Status);
        Assert.False(await h.Data.ScalarAsync<bool>("select active from tool_clients where id = $1", client));
        Assert.Equal("cancelled", await h.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", waiting));
        Assert.Equal("blocked", await h.Data.ScalarAsync<string>("select result_code from tool_proposals where id = $1", waiting));
        Assert.Equal("client", await h.Data.ScalarAsync<string>("select ended_by from tool_chat_grants"));
        // the next calls are refused with the code of the contract, and the history says so
        var statement = await h.StatementAsync(chat: "chat-1");
        Assert.Equal(HttpStatusCode.Forbidden, statement.Status);
        Assert.Equal("client_blocked", statement.Code);
        Assert.Equal("client_blocked", (await h.ProposeAsync()).Code);
        Assert.True(await h.Data.ScalarAsync<long>("select count(*) from tool_audit where result = 'client_blocked'") >= 2);
        Assert.Contains("Blocked", await person.HtmlAsync("/approvals/clients"));
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from account_audit where event = 'tool.client.block'"));
    }

    [Fact]
    public async Task Deleting_a_client_takes_its_levels_with_it_and_the_same_client_coming_back_has_no_right()
    {
        await using var h = await ToolsHost.StartAsync();
        var client = await h.ClientAsync("propose");
        var waiting = ToolsHost.ProposalOf(await h.ProposeAsync());
        var person = await h.PersonAsync(OldInstall.MemberId);
        var owner = await h.PersonAsync(OldInstall.OwnerId);
        await owner.PostAsync("/approvals/clients", false, ("do", "delete"), ("client", client.ToString()));
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from tool_clients"));          // not the owner's to delete

        Assert.Equal(HttpStatusCode.SeeOther, (await person.PostAsync("/approvals/clients", false, ("do", "delete"), ("client", client.ToString()))).Status);
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_clients"));
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_client_apps"));
        Assert.Equal("cancelled", await h.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", waiting));
        // the AI app reports it again: a new client with no level
        Assert.Equal("not_permitted", (await h.StatementAsync()).Code);
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from tool_clients"));
        Assert.NotEqual(client, await h.Data.ScalarAsync<Guid>("select id from tool_clients"));
    }

    [Fact]
    public async Task A_person_at_the_limit_loses_the_oldest_unused_client_but_never_one_with_a_level_or_a_block_or_a_recent_one()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.Data.ExecAsync("insert into tool_clients (user_id, name, via_client, created_at) select $1, 'client ' || g, 'via-client-' || g, now() from generate_series(1, $2) g", OldInstall.MemberId, ToolRules.MaxClients);
        Assert.Equal("too_many", (await h.StatementAsync(client: "brand-new-1")).Code);                 // all of them are recent: the limit stands
        Assert.Equal(HttpStatusCode.Conflict, (await h.StatementAsync(client: "brand-new-1")).Status);

        // old, but with a level / blocked / with a waiting request: kept
        await h.Data.ExecAsync("update tool_clients set created_at = now() - interval '60 days' where via_client in ('via-client-1', 'via-client-2', 'via-client-3')");
        await h.Data.ExecAsync("insert into tool_client_apps (client_id, app_id, level) select id, $1, 'read' from tool_clients where via_client = 'via-client-1'", h.AppId);
        await h.Data.ExecAsync("update tool_clients set active = false where via_client = 'via-client-2'");
        await h.Data.ExecAsync("""
            insert into tool_proposals (user_id, client_id, client_name, app_id, app_name, tool, danger, fingerprint, state)
            select user_id, id, name, $1, 'App', 'save_item', 'routine', repeat('A', 43), 'waiting' from tool_clients where via_client = 'via-client-3'
            """, h.AppId);
        Assert.Equal("too_many", (await h.StatementAsync(client: "brand-new-1")).Code);

        // old and unused: it makes room, and only it
        await h.Data.ExecAsync("update tool_clients set created_at = now() - interval '90 days' where via_client = 'via-client-4'");
        Assert.Equal("not_permitted", (await h.StatementAsync(client: "brand-new-1")).Code);          // the client was made (it has no level yet)
        Assert.Equal(ToolRules.MaxClients, await h.Data.ScalarAsync<long>("select count(*) from tool_clients"));
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_clients where via_client = 'via-client-4'"));
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from tool_clients where via_client = 'brand-new-1'"));
        Assert.Equal(3, await h.Data.ScalarAsync<long>("select count(*) from tool_clients where via_client in ('via-client-1', 'via-client-2', 'via-client-3')"));
    }
}
