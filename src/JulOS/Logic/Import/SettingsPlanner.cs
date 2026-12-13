using System.Text.Json;
using Base.Web.Settings;

namespace JulOS.Import;

/// <summary>
/// The pure plan of the settings import (step 9b): every old row goes through <see cref="SettingsMap"/>, every converted value through the NEW rule's <c>Normalize</c> (the stored text is what the rule returns, never the old text), and every row is accounted for:
/// carried, carried by an earlier step, dropped by the map, nothing in it to carry, refused (with the reason, never the value), or unknown (a key the map does not name). Settings of a person who is not carried are counted and left out.
/// </summary>
public static class SettingsPlanner
{
    public static SettingsPlan Make(OldSettings old, IReadOnlySet<Guid> carriedPeople, SettingRules rules)
    {
        var writes = new List<PlannedSetting>();
        var instance = Tally(old.Instance.Select(r => (Row: new Row(null, r.Key, r.Json), Person: (Guid?)null)), SettingScope.Instance, rules, writes, 0);

        var mine = old.Person.Where(r => carriedPeople.Contains(r.UserId)).ToList();
        // one person's rows are converted in the order of the map, so a later entry (appearance) wins over an earlier (theme) for the same new setting
        var ordered = mine.OrderBy(r => r.UserId).ThenBy(r => SettingsMap.Order(SettingScope.Person, r.Key)).ThenBy(r => r.Key, StringComparer.Ordinal);
        var person = Tally(ordered.Select(r => (Row: new Row(r.UserId, r.Key, r.Json), Person: (Guid?)r.UserId)), SettingScope.Person, rules, writes, old.Person.Count - mine.Count);
        // a later conversion of the same person and key replaces the earlier one: keep the last
        var final = writes.Select((w, i) => (w, i)).GroupBy(x => (x.w.UserId, x.w.Key)).Select(g => g.OrderBy(x => x.i).Last().w).ToList();
        return new SettingsPlan(final, instance, person with { Old = old.Person.Count }, old.Wallpapers);
    }

    private sealed record Row(Guid? UserId, string Key, string Json);

    private static SettingsTally Tally(IEnumerable<(Row Row, Guid? Person)> rows, SettingScope scope, SettingRules rules, List<PlannedSetting> writes, int notCarriedPeople)
    {
        var already = new Counter(); var dropped = new Counter(); var unknown = new Counter(); var empty = new Counter();
        var refused = new Dictionary<(string Old, string? New, string Reason), int>();
        var total = 0; var carried = 0;
        foreach (var (row, _) in rows)
        {
            total++;
            var entry = SettingsMap.Find(scope, row.Key);
            if (entry is null) { unknown.Add(row.Key); continue; }
            if (entry.Fate == SettingFate.Already) { already.Add(row.Key); continue; }
            if (entry.Fate == SettingFate.Drop) { dropped.Add(row.Key); continue; }

            JsonElement value;
            try { using var doc = JsonDocument.Parse(row.Json); value = doc.RootElement.Clone(); }
            catch (JsonException) { Refuse(refused, row.Key, null, "the value is not JSON"); continue; }
            var conversion = SettingsMap.Convert(scope, row.Key, value);
            if (conversion.Problem is { } problem) { Refuse(refused, row.Key, null, problem); continue; }
            if (conversion.Candidates.Count == 0) { empty.Add(row.Key); continue; }

            var wrote = false;
            foreach (var c in conversion.Candidates)
            {
                if (rules.Find(scope, c.Key) is not { } rule) { Refuse(refused, row.Key, c.Key, "the new JulOS has no such setting"); continue; }
                if (rule.Normalize(c.Value) is not { } stored) { Refuse(refused, row.Key, c.Key, "the rule of the new setting refuses the value"); continue; }
                writes.Add(new PlannedSetting(row.UserId, c.Key, stored));
                wrote = true;
            }
            if (wrote) carried++;
        }
        return new SettingsTally(total + notCarriedPeople, carried, notCarriedPeople, already.List, dropped.List, unknown.List, empty.List,
            [.. refused.OrderBy(r => r.Key.Old, StringComparer.Ordinal).ThenBy(r => r.Key.New, StringComparer.Ordinal).Select(r => new SettingRefusal(r.Key.Old, r.Key.New, r.Key.Reason, r.Value))]);
    }

    private static void Refuse(Dictionary<(string, string?, string), int> refused, string oldKey, string? newKey, string reason) =>
        refused[(oldKey, newKey, reason)] = refused.GetValueOrDefault((oldKey, newKey, reason)) + 1;

    private sealed class Counter
    {
        private readonly SortedDictionary<string, int> _counts = new(StringComparer.Ordinal);
        public void Add(string key) => _counts[key] = _counts.GetValueOrDefault(key) + 1;
        public IReadOnlyList<SettingKeyCount> List => [.. _counts.Select(c => new SettingKeyCount(c.Key, c.Value))];
    }
}
