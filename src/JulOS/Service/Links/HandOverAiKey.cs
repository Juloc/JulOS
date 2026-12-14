using Base.Accounts;
using Base.Core;
using Base.Service;
using JulOS.Tools;

namespace JulOS.Links;

/// <summary>
/// The AI app hands JulOS the key for its right <c>apps.manage</c> (decision 113, the door <see cref="AiPaths.Handover"/>), so the owner needs no hand step on the page of the tools: JulOS seals it as the connection to the AI app (<see cref="AppConnectionStore.SaveAsync"/>, kind
/// <c>app</c>, the base's sealed box) and <see cref="IAiEntries"/> finds it by the address that is <c>tools.ai_origin</c>. Only the AI app that the STORE installed may (its link is <c>by_store</c> and its address is that setting): 403 <c>not_store_install</c> for any other. A key that is not 20 to
/// 200 printable characters is 400 <c>bad_request</c>. Sending again replaces the key. The history gets <c>ai.handover</c> with the address; the key is never in a log or a line.
/// </summary>
[NoTool("a door of the sign-in centre for the AI app, never a tool (TOOL-04)")]
public sealed class HandOverAiKey(AppConnectionStore connections, AuditStore audit, ToolSettings tools) : Service<HandoverAsk, DoorAnswer<HandoverDone>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    private static DoorAnswer<HandoverDone> No(int status, string code, string message) => DoorAnswer<HandoverDone>.No(new DoorRefusal(status, code, message));

    protected override async ValueTask<Result<DoorAnswer<HandoverDone>>> Run(Call<HandoverAsk> c)
    {
        var found = await c.Tx.QueryAsync("""
            select a.origin, a.name, coalesce(l.by_store, false) from connected_apps a left join app_links l on l.connected_app_id = a.id
            where a.id = $1 and a.key_hash is not null and a.revoked_at is null
            """, r => (Origin: r.GetString(0), Name: r.GetString(1), ByStore: r.GetBoolean(2)), c.Ct, c.In.AppId);
        // the check of the door passed a moment ago: only a key revoked since, or an AI address changed since, can get here
        if (found.Count == 0 || await tools.AiOriginAsync(c.Ct) is not { } ai || !string.Equals(ConnectRules.OriginOf(found[0].Origin), ai, StringComparison.OrdinalIgnoreCase))
            return No(401, "unauthorized", "The key is not valid.");
        var app = found[0];
        if (!app.ByStore) return No(403, "not_store_install", "Only the AI app that the store of JulOS installed may hand over its key.");
        if (!AiHandover.KeyOk(c.In.Key)) return No(400, "bad_request", $"key is missing or not {AiHandover.MinKey} to {AiHandover.MaxKey} printable characters.");

        // the key is sealed by the base, bound to the address; one connection per address, so a second handover replaces the first
        var origin = ConnectRules.OriginOf(app.Origin)!;
        if (!await connections.SaveAsync(c.Tx, origin, ConnectionKind.App, app.Name, origin, c.In.Key, [AiEntriesHttp.ManageScope], null, null, null, null, null, null, null, c.Ct))
            return Error.Conflict("ai.handover_kind", "The address is held by a connection of another kind.");
        await audit.AddAsync(c.Tx, app.Name, "ai.handover", c.Client.Address, origin, c.Ct);
        return DoorAnswer<HandoverDone>.Yes(new HandoverDone());
    }
}
