using System.Text.Json.Nodes;
using Base.Data;
using Npgsql;

namespace JulOS.Import;

/// <summary>
/// Writes the settings part of the import (step 9b): the values the plan made through the new rules, for the installation and for each person by the id the import kept (every statement names its person, DATA-03). Like the other writers it takes the connection and the
/// transaction of its caller and never opens or commits one. Every row is read back and compared. It also words the report: what was carried, left out by the map, refused and unknown (keys and counts only, never a value).
/// </summary>
public static class SettingsWriter
{
    public static async Task WriteAsync(NpgsqlConnection conn, NpgsqlTransaction tx, SettingsPlan plan, CancellationToken ct)
    {
        foreach (var w in plan.Writes)
            if (w.UserId is { } person)
                await conn.ExecAsync(tx, "insert into user_settings (user_id, key, value) values ($1, $2, $3::text::jsonb) on conflict (user_id, key) do update set value = excluded.value, updated_at = now()", ct, person, w.Key, w.Json);
            else
                await conn.ExecAsync(tx, "insert into instance_settings (key, value) values ($1, $2::text::jsonb) on conflict (key) do update set value = excluded.value, updated_at = now()", ct, w.Key, w.Json);

        foreach (var w in plan.Writes)
        {
            string? back;
            await using (var cmd = w.UserId is { } p ? conn.Cmd(tx, "select value::text from user_settings where user_id = $1 and key = $2", p, w.Key) : conn.Cmd(tx, "select value::text from instance_settings where key = $1", w.Key))
                back = await cmd.ExecuteScalarAsync(ct) as string;
            if (back is null || !JsonNode.DeepEquals(JsonNode.Parse(back), JsonNode.Parse(w.Json)))
                throw new ImportException($"The setting {w.Key} differs from the plan after it was written.");
        }
    }

    /// <summary>The lines of the table of counts: old rows, carried, left out (the rest). A scope with no row has no line.</summary>
    public static IEnumerable<ImportCount> Counts(SettingsPlan plan)
    {
        if (plan.Instance.Old > 0) yield return new("instance_settings", plan.Instance.Old, plan.Instance.Carried, plan.Instance.Skipped);
        if (plan.Person.Old > 0) yield return new("user_settings", plan.Person.Old, plan.Person.Carried, plan.Person.Skipped);
    }

    /// <summary>The notes: one line per kind that is not empty. The doc names the reason of every dropped key.</summary>
    public static IEnumerable<string> Notes(SettingsPlan plan)
    {
        foreach (var (name, t) in new[] { ("installation", plan.Instance), ("person", plan.Person) })
        {
            if (t.Old == 0) continue;
            if (t.Already.Count > 0) yield return $"settings ({name}): carried by an earlier step: {List(t.Already)}";
            if (t.Dropped.Count > 0) yield return $"settings ({name}): left out by the map, reasons in docs/IMPORT-SETTINGS.md: {List(t.Dropped)}";
            if (t.Empty.Count > 0) yield return $"settings ({name}): nothing in them to carry: {List(t.Empty)}";
            foreach (var r in t.Refused)
                yield return $"settings ({name}): NOT written, {r.OldKey}{(r.NewKey is null ? "" : " -> " + r.NewKey)} x{r.Count}: {r.Reason}";
            if (t.Unknown.Count > 0) yield return $"settings ({name}): UNKNOWN keys, not guessed and not carried (look at them in the backup copy): {List(t.Unknown)}";
            if (t.OfPeopleNotCarried > 0) yield return $"settings ({name}): {t.OfPeopleNotCarried} row(s) belong to a person who was not carried";
        }
        if (plan.Wallpapers > 0) yield return $"wallpapers: {plan.Wallpapers} uploaded picture(s) are NOT carried (the base has no picture setting yet: a gap of the base); they stay in the backup copy of the old database";
    }

    private static string List(IReadOnlyList<SettingKeyCount> keys) => string.Join(", ", keys.Select(k => k.Count > 1 ? $"{k.Key} x{k.Count}" : k.Key));
}
