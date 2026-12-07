using Base.Accounts;
using Base.Core;
using Base.Service;

namespace JulOS.Tools;

// The person's "yes for this chat" as a list they can end (decision 22): each grant on its own, or all of them. Ending is the safe direction and asks for no proof.

/// <summary>The grants of the person (the running ones first, then what ended in the last two days), in ONE read. Never a value, never the session of the chat (only the derived id's first characters).</summary>
[NoTool("the permissions for chats are the person's own to see, never an AI's tool (TOOL-04)")]
public sealed class ReadChatGrants(TimeProvider clock) : Service<None, ChatGrantList>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<ChatGrantList>> Run(Call<None> c) =>
        new ChatGrantList(await c.Sql.QueryAsync(ChatGrants.ListSql, ChatGrants.Read, c.Ct, c.UserId, clock.GetUtcNow()));
}

/// <summary>Ends one running grant of the person: the next call of that chat asks again. Not there, not theirs or over already: <c>tool.grant_missing</c>.</summary>
[NoTool("the approval of a tool call is the person's own step, never a tool (TOOL-04)")]
public sealed class EndChatGrant(AuditStore audit, TimeProvider clock) : Service<GrantEnd, None>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override async ValueTask<Result<None>> Run(Call<GrantEnd> c)
    {
        if (c.In.Id is not { } id || !await ChatGrants.EndAsync(c.Tx, c.UserId, id, clock.GetUtcNow(), c.Ct)) return ToolErrors.GrantMissing;
        await audit.AddAsync(c.Tx, c.Caller.Name, "tool.chat.end", c.Client.Address, id.ToString(), c.Ct);
        return new None();
    }
}

/// <summary>Ends every running grant of the person.</summary>
[NoTool("the approval of a tool call is the person's own step, never a tool (TOOL-04)")]
public sealed class EndAllChatGrants(AuditStore audit, TimeProvider clock) : Service<None, int>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override async ValueTask<Result<int>> Run(Call<None> c)
    {
        var ended = await ChatGrants.EndAllAsync(c.Tx, c.UserId, clock.GetUtcNow(), c.Ct);
        if (ended > 0) await audit.AddAsync(c.Tx, c.Caller.Name, "tool.chat.end_all", c.Client.Address, ended.ToString(), c.Ct);
        return ended;
    }
}
