using Base.Data;
using JulOS.Tools;
using Npgsql;

namespace JulOS.Links;

/// <summary>
/// The origins of the apps JulOS knows (docs/ON-BASE.md step 4, S5; the list step 5 gives <c>DeskOptions.AppOrigins</c>, so a window may show them and nothing else, SEC-02): the origins of the links that are live, the addresses the store installed and still has, and the origins of the return
/// addresses of the sign-in clients that are enabled. The origins come from rows the owner or an install made, never from a request. Sorted, each once (compared without case), at most <see cref="Cap"/>. Nothing in the list is secret (an app's address is what the person opens anyway).
/// The one place of the three statements and of the rule; <see cref="JulOS.Desktop.DeskMemory"/> reads it into its memory.
/// </summary>
public static class AppOrigins
{
    public const int Cap = 50;

    // an install that ended well (the outcomes of StoreRules.Succeeded) and was not uninstalled later: the last row of its app decides
    public const string StoreSql = """
        select origin from (select distinct on (app) app, kind, state, outcome, origin from store_installs order by app, started_at desc) last
        where kind <> 'uninstall' and state = 'done' and outcome in ('ok', 'ok_no_address', 'ok_address_pending', 'address_failed') and origin is not null
        """;

    public const string LinkSql = "select a.origin from connected_apps a join app_links l on l.connected_app_id = a.id where a.revoked_at is null";
    public const string SignInSql = "select unnest(redirect_uris) from oidc_apps where enabled";

    /// <summary>The origins of the addresses, each once, sorted, at most <see cref="Cap"/> (the one rule of this list).</summary>
    public static List<string> Combine(IEnumerable<string> addresses) =>
        [.. addresses.Select(o => ToolRules.OriginOf(o)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).Take(Cap)];

    /// <summary>Reads the three lists and combines them.</summary>
    public static async Task<List<string>> ReadAsync(NpgsqlDataSource db, CancellationToken ct) => Combine(
        (await db.QueryAsync(LinkSql, r => r.GetString(0), ct))
        .Concat(await db.QueryAsync(StoreSql, r => r.GetString(0), ct))
        .Concat(await db.QueryAsync(SignInSql, r => r.GetString(0), ct)));
}
