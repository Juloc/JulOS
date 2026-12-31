using Base.Data;

namespace JulOS.Hub;

/// <summary>
/// The person a connected app names at one of JulOS's own doors (the vault and the door for the machines, decisions 42 and 56): the header <see cref="Header"/> holds the sub of <c>person_sub</c> (decision 8). An unknown sub and a blocked person are the same answer, so an
/// app learns nothing about who exists. The trust is the one the sign-in centre already gives a connected app with the right <c>signin</c>.
/// </summary>
public static class PersonSubs
{
    public const string Header = "X-JulOS-Person";

    /// <summary>The sub of a person by their id, as the apps know them (null rows: they never signed in to an app).</summary>
    public const string OfSql = "select sub from person_sub where user_id = $1";

    private const string Sql = "select p.user_id from person_sub p join users u on u.id = p.user_id and u.state = 'active' and u.hub_ended_at is null where p.sub = $1";

    /// <summary>
    /// The same, but the person must also hold a role in the calling app (the sign-in client of its link, enabled, a role the app still offers): the doors that reach a person's machines serve nobody else. A person without such a role is answered like an unknown one.
    /// The owner of the centre holds <c>admin</c> in every app without a row of <c>oidc_roles</c> (<see cref="IssuerOwner"/>, and the centre gives the owner no row): the owner passes whenever the app's client is enabled, as at the sign-in.
    /// </summary>
    private const string InAppSql = Sql + " and exists (select 1 from app_links l join oidc_apps a on a.id = l.oidc_app_id and a.enabled where l.connected_app_id = $2"
        + " and (p.user_id = (" + IssuerOwner.IdSql + ") or exists (select 1 from oidc_roles r where r.app_id = a.id and r.user_id = p.user_id and r.role = any(a.roles))))";

    /// <summary>The id of the active person a sub names, who holds a role in the connected app <paramref name="connectedAppId"/>; null for an unknown, malformed, blocked or role-less one.</summary>
    public static async ValueTask<Guid?> FindInAppAsync(ISqlRead sql, string? sub, Guid connectedAppId, CancellationToken ct) =>
        Guid.TryParse(sub, out var s) ? (await sql.QueryAsync(InAppSql, r => r.GetGuid(0), ct, s, connectedAppId)).Select(g => (Guid?)g).FirstOrDefault() : null;

    /// <summary>The id of the active person a sub names; null for an unknown, malformed or blocked one.</summary>
    public static async ValueTask<Guid?> FindAsync(SqlScope sql, string? sub, CancellationToken ct) =>
        Guid.TryParse(sub, out var s) ? (await sql.QueryAsync(Sql, r => r.GetGuid(0), ct, s)).Select(g => (Guid?)g).FirstOrDefault() : null;

    public static async ValueTask<Guid?> FindAsync(SqlTx tx, string? sub, CancellationToken ct) =>
        Guid.TryParse(sub, out var s) ? (await tx.QueryAsync(Sql, r => r.GetGuid(0), ct, s)).Select(g => (Guid?)g).FirstOrDefault() : null;
}
