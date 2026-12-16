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
/// The roles a foreign app declared at its <c>/api</c> become the client's roles (decision 129, <see cref="StandardClients.UpsertAsync"/> with roles): the first one is the most powerful, the owner of the centre holds it. A person whose role is no longer in the list loses it and their sessions
/// end (the logout is queued in the same transaction, as at every change of roles). The same list changes nothing. System: the worker of the host calls it. Gives whether the client changed; a client that is gone meanwhile is not an error.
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
        if (row.Roles.SequenceEqual(c.In.Roles)) return false;
        var made = await StandardClients.UpsertAsync(c.Tx, row.ClientId, row.Origin, new StandardPaths(row.Callback, row.SignedOut, row.Backchannel), name: row.Name, roles: c.In.Roles, alg: row.Alg, backchannelPrivate: true, at: now, ct: c.Ct);
        if (!made.Ok) return made.Error!;
        return true;
    }
}
