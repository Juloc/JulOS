namespace JulOS.Hosts;

/// <summary>
/// The roles of the two agents a machine may have (decision 93) and the pure rule that says which of them gets a request. The <c>host</c> role is the sandboxed system service and the only one that answers <c>/v1/host/*</c> (and reaches the root helper); the <c>desktop</c> role
/// is the person's session and answers everything else. The rule lives here, apart from the links, so it can be tested without a connection.
/// </summary>
public static class AgentRoute
{
    public const string Host = "host", Desktop = "desktop";

    public static readonly string[] Roles = [Host, Desktop];

    /// <summary>The start of every request for the host role; the agent routes by the same text (<c>agent_api</c> in julos-agent.py).</summary>
    public const string HostPrefix = "/v1/host/";

    public static bool IsRole(string? role) => role is Host or Desktop;

    /// <summary>Whether the path (a query is no part of it) is one of the host role.</summary>
    public static bool IsHostPath(string? path) => path is not null && path.Split('?', 2)[0].StartsWith(HostPrefix, StringComparison.Ordinal);

    /// <summary>The role that answers this path, and so the word an agent must hold to be asked in its place.</summary>
    public static string RoleFor(string? path) => IsHostPath(path) ? Host : Desktop;

    /// <summary>
    /// The link a request goes to, or null. The link of the wanted role first. Only when the machine has NO agent of that role enrolled at all (<paramref name="enrolled"/> are the roles of its rows, not of its live links: a host service that is offline is still enrolled),
    /// the other link is used, and only when its row is legacy (enrolled before the roles existed: the server marked it, <see cref="AgentRow.Legacy"/>) and its words hold the word the request needs (<c>host</c> for <c>/v1/host/*</c>, <c>desktop</c> for the rest).
    /// What an agent says in its hello never opens the fallback: a new enrolment is never legacy, whatever it claims.
    /// </summary>
    public static T? Pick<T>(string? path, T? host, T? desktop, IReadOnlyCollection<string> enrolled, Func<T, IReadOnlyList<string>> words, Func<T, bool> legacy) where T : class
    {
        var role = RoleFor(path);
        var (wanted, other) = role == Host ? (host, desktop) : (desktop, host);
        if (wanted is not null) return wanted;
        return other is not null && !enrolled.Contains(role) && legacy(other) && words(other).Contains(role) ? other : null;
    }
}
