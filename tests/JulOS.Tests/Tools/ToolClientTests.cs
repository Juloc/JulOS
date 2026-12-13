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
        await using var h = await ToolsHost.StartAsync(link: false);          // the app has no live link: it is no target
        var client = await h.ClientAsync("propose");
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from (" + ToolStore.TargetsSql + ") g"));
        var person = await h.PersonAsync(OldInstall.MemberId);
        var page = await person.HtmlAsync("/approvals/clients");
        Assert.Contains("Ask for changes", page);                                                     // the level is shown although the app is no target

        var raise = await person.PostAsync("/approvals/clients", true, ("do", "level"), ("client", client.ToString()), ("app", h.AppId.ToString()), ("level", "read"));
        Assert.Equal(HttpStatusCode.SeeOther, raise.Status);                                           // propose to read is narrowing: no proof, no target needed
        Assert.Equal("read", await h.Data.ScalarAsync<string>("select level from tool_client_apps"));
        var up = await person.PostAsync("/approvals/clients", true, ("do", "level"), ("client", client.ToString()), ("app", h.AppId.ToString()), ("level", "propose"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, up.Status);                                   // more rights only in an app the AI app can reach
        Assert.Equal("read", await h.Data.ScalarAsync<string>("select level from tool_client_apps"));
        Assert.Equal(HttpStatusCode.SeeOther, (await person.PostAsync("/approvals/clients", false, ("do", "level"), ("client", client.ToString()), ("app", h.AppId.ToString()), ("level", "none"))).Status);
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_client_apps"));
    }
}
