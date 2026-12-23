namespace JulOS.Hub;

/// <summary>
/// How a tool call claims its right in the statement: <c>read</c> (a read, or a write the app's own rules refuse), <c>approved</c> (the person tapped Allow for exactly these values, once), <c>freed</c> (the person freed the tool; the app's own per-person
/// list still decides) or <c>chat</c> (the person's "yes for this chat": all normal tools of ONE app for ONE chat, until the chat ends and 24 hours at most; base decision 394, the base's gate never runs a dangerous tool in this mode).
/// </summary>
public enum ToolMode { Read, Approved, Freed, Chat }

/// <summary>What a client may do in one app: nothing, read, or also ask the person for a write (the old <c>mcp_client_apps.level</c>).</summary>
public enum ClientLevel { None, Read, Propose }

/// <summary>An outside agent (which may have read text from outside) or the AI app's own assistant (the old <c>mcp_clients.kind</c>).</summary>
public enum ClientKind { Agent, Assistant }

/// <summary>
/// The mode of a statement, from JulOS's own records and never from what the AI app says (moved from the old <c>ToolModeRules</c>, docs/TOOL-STATEMENTS.md section 4). Every call asks for its own statement; the mode <c>chat</c> (decision 22) is the one
/// where the person's earlier "yes for this chat" (a row of <c>tool_chat_grants</c>, looked at by the door and handed in as <c>chatGranted</c>) stands for the call, so no approval is asked again for it.
/// </summary>
public static class ToolModeRules
{
    /// <summary>The methods that are no tool call: they only ever read.</summary>
    public static bool IsMethod(string tool) => tool is "tools/list" or "ping" or "initialize";

    /// <summary>The word the statement carries in its claim <c>mode</c>.</summary>
    public static string Word(ToolMode mode) => mode switch { ToolMode.Approved => "approved", ToolMode.Freed => "freed", ToolMode.Chat => "chat", _ => "read" };

    /// <summary>
    /// The mode of a call. It runs only after every refusal (unknown app or person, person mismatch, level none, bad arguments) has passed, so it never sees level none.
    /// 1: a used approval (<paramref name="approvalTaken"/>, taken by the caller with its own conditional update): <c>approved</c>. A given proposal that cannot be taken never gets here: it is refused, never quietly a lower mode.
    /// 2: a method, or level <c>read</c>: <c>read</c>. 3: level <c>propose</c> and the person's "yes for this chat" is there (<paramref name="chatGranted"/>: the same person, client, app and chat, not ended, not over): <c>chat</c>. 4: level <c>propose</c> and either the AI app's own assistant that has seen no outside text, or an agent the person trusts: <c>freed</c>. 5: everything else is <c>read</c>; an outside agent that is not trusted is never freed.
    /// Decision 139: an automatic client (<paramref name="auto"/>, the person's one tap) at level <c>propose</c> is in the mode <c>chat</c> at step 3 without a stored yes, so the base's gate runs its routine tools and refuses a dangerous one, which then waits for the person. A level <c>read</c> or <c>none</c> of an app stays what it is: an explicit no wins over auto.
    /// A chat's yes comes before the person's freed tools on purpose: the base's gate then also runs the routine writes the person did NOT free, which is what the person said yes to; a dangerous tool is still refused by the app in that mode and asks again.
    /// Decision 147: a call of a tool that gives something to the outside (<paramref name="goesOut"/>) is approved for exactly these values or it only reads: no chat yes, no automatic client, no freed tool stands for it. The app's own gate refuses
    /// it in every other mode too (base decision 904); null from the AI app means nobody said, not that it is safe.
    /// </summary>
    public static ToolMode Decide(bool isMethod, ClientLevel level, ClientKind kind, bool outside, bool trusted, bool approvalTaken, bool chatGranted = false, bool auto = false, bool goesOut = false)
    {
        if (approvalTaken) return ToolMode.Approved;
        if (goesOut) return ToolMode.Read;
        if (isMethod || level != ClientLevel.Propose) return ToolMode.Read;
        if (chatGranted || auto) return ToolMode.Chat;
        if ((kind == ClientKind.Assistant && !outside) || trusted) return ToolMode.Freed;
        return ToolMode.Read;
    }
}
