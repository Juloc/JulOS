using System.Text.Json;
using Base.Data;
using Base.Web.Settings;
using Npgsql;

namespace JulOS.Backup;

/// <summary>
/// The settings of the backup (OPS-03, all of the installation, shown on <c>/settings/backup</c> only; decision 71): <c>backup.enabled</c> (the daily run, on), <c>backup.time</c> (<c>HH:MM</c> of the server's time zone, 03:00), <c>backup.keepDays</c> (1 to 90, 14),
/// <c>backup.copyPath</c> (the second target: a folder inside the container, empty = none) and <c>backup.keyCopy</c> (a plain copy of <c>secret.key</c> beside every dump: WEAK, a thief of the folder gets the key to every password; off). A value that does not pass its rule is never
/// stored, and one that got there some other way reads as its default.
/// </summary>
public sealed class BackupSettings(NpgsqlDataSource db)
{
    public const string EnabledKey = "backup.enabled", TimeKey = "backup.time", KeepDaysKey = "backup.keepDays", CopyPathKey = "backup.copyPath", KeyCopyKey = "backup.keyCopy";
    public const int MinKeepDays = 1, MaxKeepDays = 90;

    /// <summary>The rules: what a form, a script or a leftover may store. The folder of the second target is checked again every time it is used (it may be gone, or no longer writable).</summary>
    public static IReadOnlyList<SettingRule> Rules { get; } =
    [
        SettingRule.Bool(EnabledKey, SettingScope.Instance),
        new(TimeKey, SettingScope.Instance, v => v.ValueKind == JsonValueKind.String && BackupRules.ParseTime(v.GetString()) is { } t ? Json(BackupRules.FormatTime(t)) : null),
        SettingRule.Int(KeepDaysKey, SettingScope.Instance, MinKeepDays, MaxKeepDays),
        new(CopyPathKey, SettingScope.Instance, v => v.ValueKind == JsonValueKind.String && v.GetString() is { } s && (s.Trim().Length == 0 || BackupRules.PathShapeOk(s.Trim())) ? Json(s.Trim().TrimEnd('/')) : null),
        SettingRule.Bool(KeyCopyKey, SettingScope.Instance),
    ];

    public static SettingRule RuleOf(string key) => Rules.Single(r => r.Key == key);

    private static string Json(string text) => JsonSerializer.Serialize(text);

    /// <summary>The stored form of a value, or null when the rule refuses it. <paramref name="json"/> is the value as JSON.</summary>
    public static string? Normalize(string key, string json)
    {
        try { using var doc = JsonDocument.Parse(json); return RuleOf(key).Normalize(doc.RootElement.Clone()); }
        catch (JsonException) { return null; }
    }

    public const string ReadSql = "select key, value::text from instance_settings where key like 'backup.%'";

    public static (string Key, string Json) ReadRow(NpgsqlDataReader r) => (r.GetString(0), r.GetString(1));

    /// <summary>The configuration from the stored rows: a missing or wrong value is the default.</summary>
    public static BackupConfig Parse(IEnumerable<(string Key, string Json)> rows)
    {
        var all = rows.ToDictionary(r => r.Key, r => r.Json);
        T? Value<T>(string key, Func<JsonElement, T?> read) where T : struct
        {
            if (!all.TryGetValue(key, out var json) || Normalize(key, json) is not { } stored) return null;
            using var doc = JsonDocument.Parse(stored);
            return read(doc.RootElement);
        }
        var enabled = Value(EnabledKey, e => (bool?)e.GetBoolean()) ?? true;
        var time = Value(TimeKey, e => BackupRules.ParseTime(e.GetString())) ?? BackupConfig.DefaultTime;
        var keep = Value(KeepDaysKey, e => (int?)e.GetInt32()) ?? BackupConfig.DefaultKeepDays;
        var keyCopy = Value(KeyCopyKey, e => (bool?)e.GetBoolean()) ?? false;
        string? copy = null;
        if (all.TryGetValue(CopyPathKey, out var cj) && Normalize(CopyPathKey, cj) is { } stored2) copy = JsonSerializer.Deserialize<string>(stored2) is { Length: > 0 } p ? p : null;
        return new BackupConfig(enabled, time, keep, copy, keyCopy);
    }

    public async Task<BackupConfig> ReadAsync(CancellationToken ct = default) => Parse(await db.QueryAsync(ReadSql, ReadRow, ct));
}
