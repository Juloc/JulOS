using Base.Accounts;
using Base.Core;
using Base.Service;

namespace JulOS.Tools;

// The person's "yes for this chat" as a list they can end (decision 22): each grant on its own, or all of them. Ending is the safe direction and asks for no "Really?".

/// <summary>The grants of the person (the running ones first, then what ended in the last two days), in ONE read. Never a value, never the session of the chat (only the derived id's first characters).</summary>
[NoTool("the permissions for chats are the person's own to see, never an AI's tool (TOOL-04)")]
public sealed class ReadChatGrants(TimeProvider clock, JulOS.Desktop.DeskMemory desk) : Service<None, ChatGrantList>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<ChatGrantList>> Run(Call<None> c) =>
        new ChatGrantList([.. (await c.Sql.QueryAsync(ChatGrants.ListSql, ChatGrants.Read, c.Ct, c.UserId, clock.GetUtcNow())).Select(g => g with { App = desk.NameOf(g.AppId, g.App, c.Caller) })]);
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

/// <summary>
/// <c>POST /api/tools/v1/chats/end</c>: the AI app says a chat ended; every running grant of the asking client for that chat ends (<c>ended_by</c> chat_end) and the next call of the chat asks again. Narrowing, so no "Really?" (decision 26). Another client's grant and another
/// chat's are not touched; an unknown client or no grant is a quiet no-op (idempotent). The history keeps a line when something ended.
/// </summary>
[NoTool("a door of the sign-in centre for the AI app, never a tool (TOOL-04)")]
public sealed class EndChatByAi(TimeProvider clock) : Service<ChatEndAsk, None>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    protected override async ValueTask<Result<None>> Run(Call<ChatEndAsk> c)
    {
        if (!ToolRules.IsChat(c.In.Chat)) return ToolErrors.BadChat;
        if (await ToolStore.FindClientAsync(c.Tx, c.In.Caller.ClientId, c.Ct) is not { } client) return new None();
        var ended = await ChatGrants.EndForChatAsync(c.Tx, client.Id, c.In.Chat!, clock.GetUtcNow(), c.Ct);
        if (ended > 0) await ToolStore.AuditAsync(c.Tx, client.UserId, client.Name, "-", null, "chat_end:" + ended, c.Ct);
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
