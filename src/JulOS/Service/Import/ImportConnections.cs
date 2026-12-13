using Base.Accounts;
using Base.Data;
using Npgsql;

namespace JulOS.Import;

/// <summary>
/// The operation "copy the saved connections of a restored old JulOS into the vault of the Remote app", run by the command <c>import-connections</c> (<see cref="ImportConnectionsCommand"/>); like <see cref="ImportAccounts"/> it has no caller and no permission.
/// The people and the machines come from the accounts import (they keep their ids): a connection of a person who is not there is left out. It reads and plans first, then writes in ONE transaction, and runs again without harm (what is there is skipped).
/// </summary>
/// <param name="target">The new JulOS database.</param>
/// <param name="newKey">The secret box of the NEW key: the vault seals with it.</param>
public sealed class ImportConnections(NpgsqlDataSource target, string targetConnection, SecretBox newKey)
{
    /// <param name="app">The id of the Remote app in <c>connected_apps</c>.</param>
    public async Task<ConnectionsReport> RunAsync(string stagingConnection, string oldKeyFile, Guid app, CancellationToken ct = default)
    {
        var oldKey = ImportAccounts.ReadOldKey(oldKeyFile);
        if (await target.ScalarAsync<bool>("select exists (select 1 from connected_apps where id = $1)", ct, app) is not true)
            throw new ImportException("The app id is not in connected_apps of the new JulOS: link the Remote app first and give its id.");

        var old = await OldJulOS.ReadConnectionsAsync(stagingConnection, targetConnection, ct);
        var hosts = new Dictionary<Guid, Guid>();
        foreach (var (id, owner) in await target.QueryAsync("select id, user_id from hosts", r => (r.GetGuid(0), r.GetGuid(1)), ct)) hosts[id] = owner;
        var people = (await target.QueryAsync("select id from users", r => r.GetGuid(0), ct)).ToHashSet();
        var plan = ConnectionPlanner.Make(old, oldKey, hosts);
        return await target.InTransactionAsync((conn, tx) => ConnectionWriter.WriteAsync(conn, tx, newKey, app, plan, people, TimeProvider.System.GetUtcNow(), ct), ct);
    }
}
