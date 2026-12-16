using Base.Accounts;
using Base.Core;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Diagnose;

/// <summary>A link as the question before its removal names it.</summary>
public sealed record LinkToRemove(Guid Id, string Name, string Origin, bool Live);

/// <summary>The link the question names (the owner of the centre alone, read only); a link that is not there is a 404.</summary>
[NoTool("the diagnose page is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ReadLinkToRemove : Service<Guid, LinkToRemove>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<LinkToRemove>> Run(Call<Guid> c)
    {
        var batch = c.Sql.Batch();
        var owner = batch.Add(JulOS.Store.StoreErrors.IsOwnerSql, r => r.GetBoolean(0), c.UserId);
        var link = batch.Add("select id, name, origin, revoked_at is null from connected_apps where id = $1", r => new LinkToRemove(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetBoolean(3)), c.In);
        await batch.RunAsync(c.Ct);
        if (!owner.Items.Single()) return CentreErrors.OwnerOnly;
        return link.Items.Count == 1 ? link.Items[0] : RemoveLink.Missing;
    }
}

/// <summary>
/// The owner removes a link from the list (a leftover: taken back, replaced by a newer link of the same app, or an app that is gone). A live key is taken back first, the base's own step under the lock of its origin, and the granter's hook ends what the link
/// stood for (the sign-in client, the tools), as every other end does; then the row goes, and with it what hangs on it (the link's row, its error reports). The app can be connected again from the store. A dangerous step (AUTH-15: "Really?"); the history
/// gets <c>link.remove</c> with the name and the address, never a key.
/// </summary>
[NoTool("the diagnose page is the administration of the owner, not a tool (TOOL-04)")]
public sealed class RemoveLink(ConnectStore connect, AuditStore audit, JulOS.Desktop.DeskMemory desk) : Service<Guid, None>
{
    public const string Purpose = "link.remove";

    public static readonly Error Missing = Error.NotFound("diagnose.link_missing", "This link is not there (anymore).");

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return CentreErrors.OwnerOnly;
        if (await connect.RevokeByIdAsync(c.Tx, c.In, c.Ct) is { } revoked) await connect.NotifyChangedAsync(c.Tx, revoked, revoked.Scopes, [], c.Ct);
        var gone = await c.Tx.QueryAsync("delete from connected_apps where id = $1 returning name, origin", r => (Name: r.GetString(0), Origin: r.GetString(1)), c.Ct, c.In);
        if (gone.Count == 0) return Missing;
        await audit.AddAsync(c.Tx, c.Caller.Name, Purpose, c.Client.Address, $"{gone[0].Name} ({gone[0].Origin})", c.Ct);
        desk.Poke();          // the desk reads its list again a moment later (a rollback leaves the same list)
        return new None();
    }
}
