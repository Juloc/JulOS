using System.Text.RegularExpressions;

namespace JulOS.Tools;

/// <summary>
/// The pure rules of the door for the AI app's tool calls (moved from the old <c>McpStatementDoor</c> and <c>McpGateway</c>): the shapes of what the AI app sends, the limits, and the lifetime of a "yes for this chat" (decision 22).
/// Nothing here reads a clock, a database or a request.
/// </summary>
public static partial class ToolRules
{
    [GeneratedRegex("^[A-Za-z0-9_.:/-]{1,64}$")] private static partial Regex ToolShape();
    [GeneratedRegex("^[a-z0-9_]{1,64}$")] private static partial Regex CodeShape();
    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")] private static partial Regex ClientIdShape();
    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")] private static partial Regex ChatShape();

    public const string ClientHeader = "X-Tool-Client", ClientNameHeader = "X-Tool-Client-Name";
    public const string ViaPrefix = "über die KI-App: ";
    public const int BodyCap = 80 * 1024, SmallBodyCap = 1024, MaxApp = 200;
    public const int PerClientPerMinute = 120, PerKeyPerMinute = 600, MaxOpenWaitsPerKey = 20, MaxWaitSeconds = 25;
    /// <summary>So many clients (the AI app's clients) a person has at most; one more is refused.</summary>
    public const int MaxClients = 50;
    /// <summary>A client with no level, no open request and no use for this long may be removed to make room at the limit (<see cref="MaxClients"/>).</summary>
    public static readonly TimeSpan UnusedAfter = TimeSpan.FromDays(30);
    /// <summary>The longest a chat's yes lasts, and the least that must remain for it to be signed (a statement lives 30 seconds, and the base refuses a chat that has ended).</summary>
    public static readonly TimeSpan ChatLife = TimeSpan.FromHours(24), ChatMinimum = TimeSpan.FromMinutes(1);

    public static bool IsTool(string? s) => s is not null && ToolShape().IsMatch(s);
    public static bool IsCode(string? s) => s is not null && CodeShape().IsMatch(s);
    public static bool IsClientId(string? s) => s is not null && ClientIdShape().IsMatch(s);
    /// <summary>The one shape of a chat id, for the statement, the proposal and <c>chats/end</c> alike: 1 to 64 characters of A-Z a-z 0-9 _ - (the AI app's derived id is 32 of them, but the door does not depend on it; the table and the base's reader say 1 to 64).</summary>
    public static bool IsChat(string? s) => s is not null && ChatShape().IsMatch(s);
    public static bool IsDanger(string? s) => s is "routine" or "dangerous";
    public static bool IsKind(string? s) => s is "agent" or "assistant";

    /// <summary>The name of the client from its header (URL-encoded, so umlauts get through): 1 to 60 printable characters decoded, else null.</summary>
    public static string? CleanClientName(string? raw)
    {
        string? decoded;
        try { decoded = raw is null ? null : Uri.UnescapeDataString(raw); } catch (UriFormatException) { return null; }
        var n = decoded?.Trim();
        return n is { Length: >= 1 and <= 60 } && !n.Any(char.IsControl) ? n : null;
    }

    /// <summary>The origin of an address in the one form the base compares (<see cref="Base.Accounts.ConnectRules.OriginOf"/>), or null when it is not an absolute http(s) address without user. The statement's <c>aud</c> is exactly this form.</summary>
    public static string? OriginOf(string? address) =>
        Uri.TryCreate(address?.Trim(), UriKind.Absolute, out var u) && u.Scheme is "https" or "http" && u.UserInfo.Length == 0 ? Base.Accounts.ConnectRules.OriginOf(address!.Trim()) : null;

    /// <summary>The client id the statements carry as <c>azp</c>: the id the AI app has at the hub (the base sends <c>ai</c>, the app's own id).</summary>
    public const string Azp = "ai";

    /// <summary>
    /// The mark of a danger: a request marked dangerous is never given a chat's yes (<see cref="CanChat"/>) and shows in red. The mark comes from the AI app and is not trusted; the app's own gate knows which tool is dangerous and never frees it or covers it by a chat.
    /// </summary>
    public static bool CanChat(string danger, string? chat, bool clientCanPropose) => danger == "routine" && chat is not null && clientCanPropose;

    /// <summary>
    /// The dangerous tools that may get "For this session" (decision 121): ONE fixed list of tool names, never read from the AI app, an app or a setting. A dangerous tool that is not here (<c>remove_database</c>, <c>uninstall_app_delete_data</c>,
    /// every other) asks the person every time, whatever a request says. Which APP may have it is <see cref="SessionGrantable"/>.
    /// </summary>
    public static readonly IReadOnlyList<string> SessionTools = ["open_terminal"];

    /// <summary>
    /// Whether the tool of this app may be allowed for a whole session: the tool is in <see cref="SessionTools"/> (ordinal, no case folding, no trimming) AND the app is the docker app, recognised by its link origin being the setting
    /// <c>store.dockerapp_origin</c> (both in the one form of <see cref="OriginOf"/>, compared ordinal), never by an id the app calls itself. With no setting or no link origin nothing is grantable.
    /// </summary>
    public static bool SessionGrantable(string? appOrigin, string? dockerOrigin, string? tool) =>
        tool is not null && SessionTools.Contains(tool, StringComparer.Ordinal)
        && OriginOf(appOrigin) is { } app && OriginOf(dockerOrigin) is { } docker && string.Equals(app, docker, StringComparison.Ordinal);

}
