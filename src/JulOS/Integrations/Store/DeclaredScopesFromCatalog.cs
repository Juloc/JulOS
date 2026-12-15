using Base.Accounts;
using Base.Data;
using Npgsql;

namespace JulOS.Store;

/// <summary>
/// The rights the docker app's catalog declares for the app whose link the store made at an address (the base's <see cref="IDeclaredScopes"/>, decision 776; the base's <c>WidenConnect</c> adds nothing else): the strong ones the tile shows as "Not given yet"
/// (<see cref="StoreRules.Declared"/>: <c>hubScopes</c> cut to what the store may hand out, and the AI app's own role). For any other address, an app that is not store-made there, an app whose stack does not run at that address, or no answer of the docker app: an empty set. One call of
/// the catalog per use, no cache.
/// </summary>
public sealed class DeclaredScopesFromCatalog(NpgsqlDataSource db, DockerAppClient docker) : IDeclaredScopes
{
    public async ValueTask<IReadOnlyCollection<string>> ForAsync(string origin, CancellationToken ct)
    {
        var app = (await db.QueryAsync("select l.app_id from app_links l join connected_apps a on a.id = l.connected_app_id where lower(a.origin) = lower($1) and l.by_store and l.app_id is not null and a.key_hash is not null and a.revoked_at is null", r => r.GetString(0), ct, origin)).FirstOrDefault();
        if (app is null) return [];
        try
        {
            var config = StoreSettings.Parse(await db.QueryAsync(StoreSettings.ConfigSql, StoreSettings.ReadRow, ct));
            var entry = (await (await docker.OpenAsync(config, ct)).AppsAsync(ct)).Apps.FirstOrDefault(a => a.Id == app);
            return entry is null ? [] : StoreRules.Declared(app, entry.HubScopes, entry.Address is { } host ? StoreRules.OriginOf(host) : null, origin);
        }
        catch (DockerAppException) { return []; }
    }
}
