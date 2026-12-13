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
}
