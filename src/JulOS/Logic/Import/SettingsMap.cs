using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Web;
using Base.Web.Desk;
using Base.Web.Settings;

namespace JulOS.Import;

/// <summary>What becomes of an old setting: it is carried to a setting of the new JulOS (converted), it was carried by an earlier step of the import, or it is left out for a reason.</summary>
public enum SettingFate { Carry, Already, Drop }

/// <summary>One key of the old settings: its scope, its fate, the new key(s) it goes to (Carry) and the reason (Drop) or the step that carries it (Already). docs/IMPORT-SETTINGS.md prints this table.</summary>
public sealed record SettingMapEntry(SettingScope Scope, string Key, SettingFate Fate, string Target, string Why);

/// <summary>A value for a new setting, still to be checked by that setting's rule.</summary>
public sealed record SettingCandidate(string Key, JsonElement Value);

/// <summary>The conversion of one old row: the values for the new settings, or why the row cannot be converted (its meaning would change, or it is not in the old form).</summary>
public sealed record SettingConversion(IReadOnlyList<SettingCandidate> Candidates, string? Problem);

/// <summary>
/// The ONE table of the settings import (step 9b): every key the old JulOS wrote, in <c>instance_settings</c> and in <c>user_settings</c>, exactly once, and what becomes of it (decisions 82 to 86). Pure: no database, no clock. A key that is not in
/// this table is UNKNOWN and is listed in the import's report, never guessed. The new rules are the gate for every value (<see cref="SettingsPlanner"/>): this table converts, it never decides what is allowed.
/// The order of the person's entries matters: a later entry wins over an earlier one for the same new setting (<c>appearance</c> over <c>theme</c> for the colour).
/// </summary>
public static partial class SettingsMap
{
    /// <summary>The seed the old JulOS gave everybody who never chose a colour (its <c>resetAllAppearance</c>): not a choice, so not carried as the person's colour.</summary>
    public const string OldDefaultSeed = "#9a67ea";

    private const SettingScope I = SettingScope.Instance, P = SettingScope.Person;

    public static IReadOnlyList<SettingMapEntry> Entries { get; } =
    [
        // the installation
        new(I, "oidc.issuer", SettingFate.Already, "oidc.issuer", "carried with the sign-in centre (step 3b)"),
        new(I, "oidc.owner", SettingFate.Already, "oidc.owner", "carried as the pinned owner (step 3a)"),
        new(I, "security.trustedProxies", SettingFate.Carry, "proxy.trusted", "the same list of addresses and networks; an empty list is not carried (old: trust nobody; new: empty means the private networks)"),
        new(I, "security.allowedHosts", SettingFate.Drop, "", "the list of target hosts of remote connections, files and the proxy app: those features left JulOS"),
        new(I, "security.stepUp", SettingFate.Drop, "", "a critical step asks \"Really?\" on the same page (AUTH-15, decision 762); there is no window to set"),
        new(I, "security.confirmMode", SettingFate.Drop, "", "how the old shell confirmed dangerous actions of remote and files; the new JulOS asks \"Really?\" on the same page"),
        new(I, "security.filesWrite", SettingFate.Drop, "", "the files app left JulOS (its own app now)"),
        new(I, "security.filesPreviewMb", SettingFate.Drop, "", "the files app left JulOS (its own app now)"),
        new(I, "backup.copyKey", SettingFate.Drop, "", "the plain copy of the key is weak and asks \"Really?\" to switch on (decision 72): switch it on again at /settings/backup if wanted"),
        new(I, "backup.recovery", SettingFate.Drop, "", "wraps the OLD secret key and cannot apply: make a new recovery key at /settings/backup"),
        new(I, "backup.recoveryPending", SettingFate.Drop, "", "a recovery key that was never confirmed, wrapping the OLD secret key: make a new one at /settings/backup"),
        new(I, "modules.switches", SettingFate.Drop, "", "the modules (proxy, DDNS, services) left JulOS"),
        new(I, "family.embed", SettingFate.Drop, "", "a cache of what the apps said about framing; the desk reads it again from each app's /api/about"),
        new(I, "mcp.enabled", SettingFate.Drop, "", "the old MCP door is not in the new cut; agents go through the agent door and the AI approvals"),
        new(I, "ai.link", SettingFate.Drop, "", "holds a key of the AI app sealed with the OLD secret key and for the old apps.manage way; the AI app reconnects like every app (links, step 4)"),
        new(I, "ai.link.pending", SettingFate.Drop, "", "state of an unfinished link, nothing to carry"),

        // each person
        new(P, "lang", SettingFate.Carry, "lang", "{lang: de | en | system} becomes the word"),
        new(P, "theme", SettingFate.Carry, "scheme, accent", "scheme: auto | light | dark as it is; seed: a colour that is not the old default becomes the accent, 'system' and the old default are not a choice"),
        new(P, "appearance", SettingFate.Carry, "accent, desk.dock", "accent as it is (wins over the theme's seed); dock.side becomes the side of the desk's dock; background, picture, dimming, dock mode and size, icon sizes and styles have nothing to go to"),
        new(P, "keybar", SettingFate.Drop, "", "the key bar of the remote terminal (remote app)"),
        new(P, "touch", SettingFate.Drop, "", "touch control of the remote desktop (remote app)"),
        new(P, "files", SettingFate.Drop, "", "the view of the files explorer (files app)"),
        new(P, "dock.pins", SettingFate.Drop, "", "Linux programs of a connection pinned in the dock: the remote app's"),
        new(P, "desktop.icons", SettingFate.Drop, "", "icons placed in grid cells of a free desktop for places that no longer exist (apps of the old shell, connections); the new desk has no grid and lists every app the person has a role in"),
        new(P, "apps.library", SettingFate.Drop, "", "the apps added to the old 'Apps' library, how each opens and the modules hidden; the new desk shows every app the person has a role in"),
        new(P, "hostActions", SettingFate.Drop, "", "a pause switch for actions on machines (the old host app)"),
    ];

    private static readonly Dictionary<(SettingScope, string), int> Index = Entries.Select((e, i) => (e, i)).ToDictionary(x => (x.e.Scope, x.e.Key), x => x.i);

    public static SettingMapEntry? Find(SettingScope scope, string key) => Index.TryGetValue((scope, key), out var i) ? Entries[i] : null;

    /// <summary>The place of an entry in the table: the order in which one person's rows are converted.</summary>
    public static int Order(SettingScope scope, string key) => Index.GetValueOrDefault((scope, key), int.MaxValue);

    /// <summary>The rules of the new JulOS as the host registers them (the same list as <c>AddBase</c> makes), for a plan and a test that every target has a rule.</summary>
    public static SettingRules RulesOf(BaseAppOptions options) => new([
        .. SettingRules.OfTheBase, .. (options.Files is null ? [] : SettingRules.OfFiles), .. (options.Desk is null ? [] : DeskRules.All), .. (options.Registration is null ? [] : SettingRules.OfRegistration), .. options.Settings]);

    /// <summary>Converts one old value of a <see cref="SettingFate.Carry"/> key. Never throws: a value that is not in the old form is a problem, not a crash.</summary>
    public static SettingConversion Convert(SettingScope scope, string key, JsonElement value) => (scope, key) switch
    {
        (I, "security.trustedProxies") => Proxies(value),
        (P, "lang") => Lang(value),
        (P, "theme") => Theme(value),
        (P, "appearance") => Appearance(value),
        _ => new([], "no conversion is written for this key"),
    };

    private static SettingConversion Proxies(JsonElement v) =>
        v.ValueKind != JsonValueKind.Array ? Bad("not a list")
        : v.GetArrayLength() == 0 ? Bad("an empty list meant 'trust nobody' in the old JulOS; an empty list in the new one means the private networks")
        : new([new("proxy.trusted", v.Clone())], null);

    private static SettingConversion Lang(JsonElement v) =>
        v.ValueKind == JsonValueKind.Object && Text(v, "lang") is { } lang ? new([new("lang", Str(lang))], null) : Bad("not in the old form {lang}");

    private static SettingConversion Theme(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Object) return Bad("not in the old form {seed, scheme}");
        var list = new List<SettingCandidate>();
        if (Text(v, "scheme") is { } scheme) list.Add(new("scheme", Str(scheme)));
        if (Text(v, "seed") is { } seed && Hex().IsMatch(seed) && !seed.Equals(OldDefaultSeed, StringComparison.OrdinalIgnoreCase)) list.Add(new("accent", Str(seed)));
        return new(list, null);
    }

    private static SettingConversion Appearance(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Object) return Bad("not in the old form of the appearance");
        var list = new List<SettingCandidate>();
        if (Text(v, "accent") is { } accent) list.Add(new("accent", Str(accent)));
        if (v.TryGetProperty("dock", out var dock) && dock.ValueKind == JsonValueKind.Object && Text(dock, "side") is { } side) list.Add(new(DeskRules.Dock, Str(side)));
        return new(list, null);
    }

    private static SettingConversion Bad(string why) => new([], why);

    private static string? Text(JsonElement o, string name) => o.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String ? p.GetString() : null;

    private static JsonElement Str(string s) => JsonSerializer.SerializeToElement(s);

    [GeneratedRegex("^#[0-9a-fA-F]{6}$")] private static partial Regex Hex();
}
