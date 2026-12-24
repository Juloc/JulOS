namespace JulOS.Store;

/// <summary>
/// The categories of the store, the one place: the words a source writes, in German or English, are one category with one key, one text per language (<c>store.cat.&lt;key&gt;</c>), one symbol and one colour; so "Files" and "Dateien" are one. A word nobody knows stays as it came. Pure.
/// </summary>
public static class StoreCategories
{
    private sealed record Known(string Key, string Symbol, string[] Words);

    private static readonly Known[] All =
    [
        new("productivity", "check-circle", ["productivity", "produktivität"]),
        new("files", "folder", ["files", "dateien"]),
        new("media", "image", ["media", "medien"]),
        new("communication", "mail", ["communication", "kommunikation"]),
        new("business", "briefcase", ["business", "company", "firma", "unternehmen", "geschäft"]),
        new("finance", "wallet", ["finance", "finanzen"]),
        new("developer", "terminal", ["developer", "development", "entwickler", "entwicklung"]),
        new("fun", "gamepad", ["fun", "games", "spaß", "spass", "spiele", "unterhaltung"]),
        new("health", "heart", ["health", "gesundheit"]),
        new("home", "home", ["home", "household", "haus", "zuhause", "haushalt"]),
        new("monitoring", "activity", ["monitoring", "überwachung"]),
        new("tools", "scissors", ["tools", "werkzeuge"]),
        new("system", "cpu", ["system"]),
        new("websites", "globe", ["websites", "webseiten"]),
        new("security", "shield", ["security", "sicherheit"]),
        new("network", "wifi", ["network", "netzwerk"]),
        new("ai", "bot", ["ai", "ki"]),
        new("education", "school", ["education", "school", "bildung", "schule"]),
        new("music", "music", ["music", "musik"]),
    ];

    private static Known? Find(string category) => All.FirstOrDefault(k => k.Words.Contains(category.Trim(), StringComparer.OrdinalIgnoreCase));

    /// <summary>The key of a known word, else the word itself.</summary>
    public static string Key(string category) => Find(category)?.Key ?? category;

    /// <summary>The text key of a known category; null for a word nobody knows (it is shown as it came).</summary>
    public static string? TextKey(string category) => Find(category) is { } known ? "store.cat." + known.Key : null;

    /// <summary>The symbol of a category, each its own; an unknown one has the neutral tag.</summary>
    public static string Symbol(string category) => Find(category)?.Symbol ?? "tag";

    /// <summary>Every word the search finds a category by.</summary>
    public static IReadOnlyList<string> Words(string category) => Find(category)?.Words ?? [category];

    /// <summary>The keys of the known categories (a test asks each for its texts).</summary>
    public static IReadOnlyList<string> Keys => [.. All.Select(k => k.Key)];
}
