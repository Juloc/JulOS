namespace JulOS.Hub;

/// <summary>How a tool call claims its right in the statement: <c>read</c> (a read, or a write the app's own rules refuse), <c>approved</c> (the person tapped Allow for exactly these values, once) or <c>freed</c> (the person freed the tool; the app's own per-person list still decides).</summary>
public enum ToolMode { Read, Approved, Freed }

/// <summary>What a client may do in one app: nothing, read, or also ask the person for a write (the old <c>mcp_client_apps.level</c>).</summary>
public enum ClientLevel { None, Read, Propose }

/// <summary>An outside agent (which may have read text from outside) or the AI app's own assistant (the old <c>mcp_clients.kind</c>).</summary>
public enum ClientKind { Agent, Assistant }

/// <summary>
/// The mode of a statement, from JulOS's own records and never from what the AI app says (moved from the old <c>ToolModeRules</c>, docs/TOOL-STATEMENTS.md section 4). This is the mode "per call": every call asks for its own statement. <b>The seam for the mode "chat"</b>
/// (a later slice, docs/ON-BASE.md): a person who opens a chat with the assistant would grant a window for the whole chat instead of one statement per call; it enters HERE as one more input of <see cref="Decide"/> and one more <see cref="ToolMode"/>, and the base's reader
/// (which knows exactly <c>read</c>, <c>approved</c> and <c>freed</c>) would have to learn it first. Nothing of it is built.
/// </summary>
public static class ToolModeRules
{
    /// <summary>The methods that are no tool call: they only ever read.</summary>
    public static bool IsMethod(string tool) => tool is "tools/list" or "ping" or "initialize";

    /// <summary>The word the statement carries in its claim <c>mode</c>.</summary>
    public static string Word(ToolMode mode) => mode switch { ToolMode.Approved => "approved", ToolMode.Freed => "freed", _ => "read" };

    /// <summary>
    /// The mode of a call. It runs only after every refusal (unknown app or person, person mismatch, level none, bad arguments) has passed, so it never sees level none.
    /// 1: a used approval (<paramref name="approvalTaken"/>, taken by the caller with its own conditional update): <c>approved</c>. A given proposal that cannot be taken never gets here: it is refused, never quietly a lower mode.
    /// 2: a method, or level <c>read</c>: <c>read</c>. 3: level <c>propose</c> and either the AI app's own assistant that has seen no outside text, or an agent the person trusts: <c>freed</c>. 4: everything else is <c>read</c>; an outside agent that is not trusted is never freed.
    /// </summary>
    public static ToolMode Decide(bool isMethod, ClientLevel level, ClientKind kind, bool outside, bool trusted, bool approvalTaken)
    {
        if (approvalTaken) return ToolMode.Approved;
        if (isMethod || level != ClientLevel.Propose) return ToolMode.Read;
        if ((kind == ClientKind.Assistant && !outside) || trusted) return ToolMode.Freed;
        return ToolMode.Read;
    }
}
