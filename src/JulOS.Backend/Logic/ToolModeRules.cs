using JulOS.Backend.Data;

namespace JulOS.Backend.Logic;

/// <summary>
/// How a tool call claims its right in the hub statement (docs/TOOL-STATEMENTS.md): <c>read</c> (a read, or a write the app's own rules refuse), <c>approved</c> (the person tapped Allow for exactly these values, once) or <c>freed</c> (the person freed the
/// tool; the app's own per-person list still decides, and the app never frees a Dangerous tool). JulOS picks the mode from its own records, never from what the AI app says.
/// </summary>
public static class ToolModeRules
{
    public const string Read = "read", Approved = "approved", Freed = "freed";

    /// <summary>The methods that are no tool call: they only ever read.</summary>
    public static bool IsMethod(string tool) => tool is "tools/list" or "ping" or "initialize";

    /// <summary>
    /// The mode of a call. Runs only after every refusal (unknown app or person, person mismatch, level none, bad arguments) has passed, so it never sees level none.
    /// <list type="number">
    /// <item>A used approval (<paramref name="approvalTaken"/>, taken with its own conditional update by the caller): <c>approved</c>. A given proposal that cannot be taken never gets here: it is a 409, never a quiet fallback to a lower mode.</item>
    /// <item>A method (<c>tools/list</c>, <c>ping</c>, <c>initialize</c>), or level <c>read</c>: <c>read</c>.</item>
    /// <item>Level <c>propose</c> and either the AI app's own assistant that has seen no outside text (kind <c>assistant</c>, <paramref name="outside"/> false), or an agent the person trusts (owner's decision 2): <c>freed</c>.</item>
    /// <item>Everything else: <c>read</c>. An outside agent that is not trusted is never <c>freed</c>.</item>
    /// </list>
    /// </summary>
    public static string Decide(bool isMethod, string level, string kind, bool outside, bool trusted, bool approvalTaken)
    {
        if (approvalTaken) return Approved;
        if (isMethod || level != McpClientKind.LevelPropose) return Read;
        if ((kind == McpClientKind.Assistant && !outside) || trusted) return Freed;
        return Read;
    }
}
