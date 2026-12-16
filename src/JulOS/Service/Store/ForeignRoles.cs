using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>The foreign clients the roles round asks (decision 129): every one the docker app's door made. System: the worker of the host calls it, no person and no address. Only reads.</summary>
public sealed class ReadForeignClients : Service<None, List<ForeignClientRow>>
{
    public override ServiceInfo Info => ServiceInfo.System(Op.Read);

    protected override async ValueTask<Result<List<ForeignClientRow>>> Run(Call<None> c)
    {
        List<ForeignClientRow> rows = await c.Sql.QueryAsync("""
            select a.id, a.client_id, a.name, f.origin, f.callback, f.signed_out, f.backchannel, a.id_token_signed_response_alg, a.roles, f.roles_from_app
            from foreign_clients f join oidc_apps a on a.id = f.oidc_app_id order by f.created_at, a.id
            """, r => new ForeignClientRow(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetString(4), r.TextOrNull(5), r.TextOrNull(6), r.GetString(7), r.GetFieldValue<string[]>(8), r.GetBoolean(9)), c.Ct);
        return rows;
    }
}

/// <summary>
/// The roles a foreign app declared at its <c>/api</c> are ADDED to the client's roles (decision 129): a role the client does not have yet is appended at the END, so the first role (the owner's) and the order stay, and no person loses a role or a session. Taking a role away or changing the order is
/// the owner's job in the centre. The registration default role (null means the last role, <c>oidc_apps.default_role</c>) is pinned to what it was before the append, so a new role never becomes the one people get by themselves. The same list changes nothing. At most
/// <see cref="AppRules.MaxRoles"/> roles in all (what does not fit is left out). System: the worker of the host calls it. Gives whether the client changed; a client that is gone meanwhile is not an error.
/// </summary>
public sealed class ApplyForeignRoles(TimeProvider clock) : Service<ForeignRolesSet, bool>
{
    public override ServiceInfo Info => ServiceInfo.System(Op.Write);

    protected override async ValueTask<Result<bool>> Run(Call<ForeignRolesSet> c)
    {
        var now = clock.GetUtcNow();
        var row = (await c.Tx.QueryAsync("""
            select a.client_id, a.name, f.origin, f.callback, f.signed_out, f.backchannel, a.id_token_signed_response_alg, a.roles
            from foreign_clients f join oidc_apps a on a.id = f.oidc_app_id where a.id = $1
            """, r => new ForeignClientRow(c.In.Id, r.GetString(0), r.GetString(1), r.GetString(2), r.GetString(3), r.TextOrNull(4), r.TextOrNull(5), r.GetString(6), r.GetFieldValue<string[]>(7), false), c.Ct, c.In.Id)).FirstOrDefault();
        if (row is null) return false;
        await c.Tx.ExecAsync("update foreign_clients set roles_read_at = $2, roles_from_app = true where oidc_app_id = $1", c.Ct, c.In.Id, now);
        var added = c.In.Roles.Where(r => !row.Roles.Contains(r)).Take(Math.Max(0, AppRules.MaxRoles - row.Roles.Length)).ToArray();
        if (added.Length == 0) return false;
        // the lowest role so far stays what people get by themselves: pin it before the list grows
        await c.Tx.ExecAsync("update oidc_apps set default_role = coalesce(default_role, $2) where id = $1", c.Ct, c.In.Id, row.Roles[^1]);
        var made = await StandardClients.UpsertAsync(c.Tx, row.ClientId, row.Origin, new StandardPaths(row.Callback, row.SignedOut, row.Backchannel), name: row.Name, roles: [.. row.Roles, .. added], alg: row.Alg, backchannelPrivate: true, at: now, ct: c.Ct);
        if (!made.Ok) return made.Error!;
        return true;
    }
}
