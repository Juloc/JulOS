using System.Text.Json;
using Base.Data;
using Npgsql;

namespace JulOS.Hub;

/// <summary>
/// "Set once in JulOS, valid everywhere" (decision 165): what the apps of the family hear of a person: language, time zone, light or dark, colour and density, as the person set them in JulOS. A value that is not set is left out, and so is one that says "not set"
/// in words (<c>system</c>, <c>device</c>, <c>app</c>). Key to the value as plain text, under the names of the settings.
/// </summary>
public static class PersonLook
{
    private const string Sql = "select s.key, s.value #>> '{}' from user_settings s where s.user_id = $1 and s.key in ('lang', 'scheme', 'accent', 'density', 'zone') and s.value #>> '{}' not in ('system', 'device', 'app')";

    private const string OfSubSql = "select s.key, s.value #>> '{}' from user_settings s join person_sub p on p.user_id = s.user_id where p.sub = $1 and s.key in ('lang', 'scheme', 'accent', 'density', 'zone') and s.value #>> '{}' not in ('system', 'device', 'app')";

    private static (string Key, string Value) Pair(NpgsqlDataReader r) => (r.GetString(0), r.GetString(1));

    public static async ValueTask<IReadOnlyDictionary<string, string>> ReadAsync(SqlTx tx, Guid userId, CancellationToken ct) =>
        (await tx.QueryAsync(Sql, Pair, ct, userId)).ToDictionary(x => x.Key, x => x.Value);

    /// <summary>The same for the person the apps know by this <c>sub</c>; a person who is gone has nothing set.</summary>
    public static async Task<IReadOnlyDictionary<string, string>> OfSubAsync(NpgsqlDataSource db, Guid sub, CancellationToken ct) =>
        (await db.QueryAsync(OfSubSql, Pair, ct, sub)).ToDictionary(x => x.Key, x => x.Value);

    /// <summary>The claims of the values: the standard <c>locale</c> and <c>zoneinfo</c> and the family's one object <c>base_ui</c> with <c>scheme</c>, <c>accent</c> and <c>density</c>.</summary>
    public static void Write(Utf8JsonWriter w, IReadOnlyDictionary<string, string> look)
    {
        if (look.TryGetValue("lang", out var lang)) w.WriteString("locale", lang);
        if (look.TryGetValue("zone", out var zone)) w.WriteString("zoneinfo", zone);
        if (!look.ContainsKey("scheme") && !look.ContainsKey("accent") && !look.ContainsKey("density")) return;
        w.WriteStartObject("base_ui");
        foreach (var key in (ReadOnlySpan<string>)["scheme", "accent", "density"])
            if (look.TryGetValue(key, out var value)) w.WriteString(key, value);
        w.WriteEndObject();
    }
}
