using Base.Data;

namespace JulOS.Hub;

/// <summary>
/// The person a connected app names at one of JulOS's own doors (the vault and the door for the machines, decisions 42 and 56): the header <see cref="Header"/> holds the sub of <c>person_sub</c> (decision 8). An unknown sub and a blocked person are the same answer, so an
/// app learns nothing about who exists. The trust is the one the sign-in centre already gives a connected app with the right <c>signin</c>.
/// </summary>
public static class PersonSubs
{
    public const string Header = "X-JulOS-Person";

    private const string Sql = "select p.user_id from person_sub p join users u on u.id = p.user_id and u.state = 'active' where p.sub = $1";

    /// <summary>The id of the active person a sub names; null for an unknown, malformed or blocked one.</summary>
    public static async ValueTask<Guid?> FindAsync(SqlScope sql, string? sub, CancellationToken ct) =>
        Guid.TryParse(sub, out var s) ? (await sql.QueryAsync(Sql, r => r.GetGuid(0), ct, s)).Select(g => (Guid?)g).FirstOrDefault() : null;

    public static async ValueTask<Guid?> FindAsync(SqlTx tx, string? sub, CancellationToken ct) =>
        Guid.TryParse(sub, out var s) ? (await tx.QueryAsync(Sql, r => r.GetGuid(0), ct, s)).Select(g => (Guid?)g).FirstOrDefault() : null;
}
