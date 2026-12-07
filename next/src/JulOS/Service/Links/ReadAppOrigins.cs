using Base.Core;
using Base.Service;
using JulOS.Tools;

namespace JulOS.Links;

/// <summary>
/// The origins of the apps JulOS knows (docs/ON-BASE.md step 4, S5; the list step 5 gives <c>DeskOptions.AppOrigins</c>, so a window may show them and nothing else, SEC-02): the origins of the links that are live, the addresses the store installed and still has, and the origins of the return
/// addresses of the sign-in clients that are enabled. The origins come from rows the owner or an install made, never from a request. Sorted, each once (compared without case), at most <see cref="Cap"/>. Any signed-in person asks; nothing in the answer is secret (an app's address is what the
/// person opens anyway).
/// </summary>
[NoTool("a list for the desktop, not something the AI asks")]
public sealed class ReadAppOrigins : Service<None, IReadOnlyList<string>>
{
    public const int Cap = 50;

    public override ServiceInfo Info => new(Op.Read, Permissions.Session, Area.User);

    // an install that ended well (the outcomes of StoreRules.Succeeded) and was not uninstalled later: the last row of its app decides
    internal const string StoreSql = """
        select origin from (select distinct on (app) app, kind, state, outcome, origin from store_installs order by app, started_at desc) last
        where kind <> 'uninstall' and state = 'done' and outcome in ('ok', 'ok_no_address', 'ok_address_pending', 'address_failed') and origin is not null
        """;

    protected override async ValueTask<Result<IReadOnlyList<string>>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var links = batch.Add(LinkSql, r => r.GetString(0));
        var store = batch.Add(StoreSql, r => r.GetString(0));
        var signIn = batch.Add(SignInSql, r => r.GetString(0));
        await batch.RunAsync(c.Ct);
        return Combine(links.Items.Concat(store.Items).Concat(signIn.Items));
    }

    internal const string LinkSql = "select a.origin from connected_apps a join app_links l on l.connected_app_id = a.id where a.revoked_at is null";
    internal const string SignInSql = "select unnest(redirect_uris) from oidc_apps where enabled";

    /// <summary>The origins of the addresses, each once, sorted, at most <see cref="Cap"/> (the one rule of this list, also used by the desk's memory).</summary>
    internal static List<string> Combine(IEnumerable<string> addresses) =>
        [.. addresses.Select(o => ToolRules.OriginOf(o)).OfType<string>().Distinct(StringComparer.OrdinalIgnoreCase).Order(StringComparer.Ordinal).Take(Cap)];
}
