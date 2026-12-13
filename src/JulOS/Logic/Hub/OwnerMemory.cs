using Base.Data;
using Base.Service;
using Npgsql;

namespace JulOS.Hub;

/// <summary>
/// Who the owner of the centre is, kept in memory for the one question that must not read the database: the menu's check of a place (<c>Place.Check</c> of the base, decision 400) shows "Centre" only to the owner and not to another administrator who holds the permission.
/// It is loaded at the start, told by <c>SetCentreOwner</c> and corrected by every read of the centre. It is NO guard: the page and its services still ask the database (decision 18); an owner that is not known yet shows the place to whoever holds the permission, and
/// a stale value only shows or hides a menu entry.
/// </summary>
public sealed class OwnerMemory
{
    private volatile object? _id;          // a boxed Guid (a whole value is read and written at once), null while the owner is not known

    public void Set(Guid? id) => _id = id is { } v ? v : null;

    /// <summary>True for the owner, and for everybody while the owner is not known (the permission decides then).</summary>
    public bool IsOwner(Caller c) => _id is not Guid id || id == c.UserId;

    public async Task LoadAsync(NpgsqlDataSource db, CancellationToken ct) =>
        Set(await db.ScalarAsync<Guid?>($"select ({IssuerOwner.IdSql})", ct));
}
