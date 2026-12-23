using System.Text.Json;
using Base.Data;
using JulOS.Hub;
using Base.Web.Settings;
using JulOS.Tools;
using Npgsql;

namespace JulOS.Store;

/// <summary>
/// The two settings of the store (OPS-03, instance, origins): <see cref="DockerKey"/> the address of the docker app (the connected app whose key, with the scope <c>install</c>, opens its door <c>/api/install/v1</c>) and <see cref="InnerKey"/> the address under which an installed app's
/// container reaches JulOS when the public one is out of reach (hairpin, decision 406 of the base: it goes into the app's <c>install.json</c> as <c>hubInner</c>). Both are the owner's, set on <c>/store/settings</c>; unset means "no store" and "no inner address".
/// </summary>
public sealed class StoreSettings(NpgsqlDataSource db)
{
    public const string DockerKey = "store.dockerapp_origin", InnerKey = "store.hub_inner", AccessKey = "store.default_access";

    public static SettingRule DockerRule => Rule(DockerKey);
    public static SettingRule InnerRule => Rule(InnerKey);

    public static SettingRule AccessRule => new(AccessKey, SettingScope.Instance, v =>
        v.ValueKind == JsonValueKind.String && v.GetString() is StoreAccess.Home or StoreAccess.Protected ? ToolSettings.Quote(v.GetString()!) : null);

    private static SettingRule Rule(string key) => new(key, SettingScope.Instance, v =>
        v.ValueKind == JsonValueKind.String && ToolRules.OriginOf(v.GetString()) is { } origin && origin == v.GetString() ? ToolSettings.Quote(origin) : null);

    /// <summary>The three values a call to the docker app needs, in ONE statement (to run on the connection of the request or of the transaction that is open: <c>await c.Sql.QueryAsync(ConfigSql, StoreSettings.ReadRow, ...)</c> then <see cref="Parse"/>).</summary>
    public const string ConfigSql = "select key, value #>> '{}' from instance_settings where key in ('store.dockerapp_origin', 'store.hub_inner', 'store.default_access', 'oidc.issuer')";

    public static (string Key, string? Value) ReadRow(NpgsqlDataReader r) => (r.GetString(0), r.TextOrNull(1));

    /// <summary>The rows of <see cref="ConfigSql"/> as the config: an origin that is not one is "not set", never a guess.</summary>
    public static StoreConfig Parse(IEnumerable<(string Key, string? Value)> rows)
    {
        string? Get(string key) => rows.Where(r => r.Key == key).Select(r => r.Value).FirstOrDefault();
        string? Origin(string key) => ToolRules.OriginOf(Get(key)) is { } origin && origin == Get(key) ? origin : null;
        return new StoreConfig(Origin(DockerKey), Origin(InnerKey), IssuerRules.CheckIssuer(Get(IssuerSettings.Key)).Issuer, StoreAccess.DefaultOf(Get(AccessKey)));
    }

    /// <summary>The same for a caller with no request (the worker): one trip.</summary>
    public async Task<StoreConfig> ReadAsync(CancellationToken ct = default) => Parse(await db.QueryAsync(ConfigSql, ReadRow, ct));
}

/// <summary>What the store needs of the settings: the address of the docker app, the inner address of JulOS for installed apps and the address of the centre (the hub of an app's link).</summary>
public sealed record StoreConfig(string? DockerOrigin, string? HubInner, string? Issuer, string DefaultAccess = StoreAccess.Protected);
