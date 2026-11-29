using System.Text;
using System.Text.Json;
using System.Text.Encodings.Web;
using System.Text.RegularExpressions;

namespace JulOS.Backend.Logic;

/// <summary>
/// Einstellungen, die der Server je Benutzer merkt (Tastenleiste, Themenfarbe, Sprache, Aussehen). Es gibt nur diese Schluessel, und jeder Wert wird geprueft und neu
/// geschrieben: unbekannte Felder fallen weg, Laengen und Zahl der Eintraege sind begrenzt. So kann ein Browser dem Server nichts Beliebiges unterschieben.
/// </summary>
public static partial class SettingsRules
{
    public const string Keybar = "keybar";
    public const string Theme = "theme";
    public const string Lang = "lang";
    public const string Files = "files";
    public const string Appearance = "appearance";
    public const string Touch = "touch";
    public const string DockPins = "dock.pins";
    public const string DesktopIcons = "desktop.icons";
    public const string AppsLibrary = "apps.library";
    public static readonly IReadOnlyList<string> Keys = [Keybar, Theme, Lang, Files, Appearance, Touch, DockPins, DesktopIcons, AppsLibrary];

    public const int MaxPins = 100, MaxClosed = 200, MaxIconOverrides = 200;

    public const int MaxRows = 12, MaxItemsPerRow = 60;

    /// <summary>Angeheftete Linux-Programme im Dock (docs/DOCK.md): so viele Verbindungen, so viele Programme je Verbindung, so lang eine Programmkennung. Dieselben Grenzen hat remote-apps.js.</summary>
    public const int MaxPinConnections = 20, MaxPinsPerConnection = 24, MaxPinIdLength = 200;

    /// <summary>Symbole auf dem Desktop (docs/SHELL-UMBAU.md Punkt 13): so viele, so weit im Raster. Dieselben Grenzen hat desktop-icons.js.</summary>
    public const int MaxDesktopIcons = 200, MaxIconCell = 99;
    /// <summary>Die App "Apps" (Punkt 13): so viele hinzugefuegte Apps der Familie.</summary>
    public const int MaxFamilyApps = 50;
    private static readonly string[] IconKinds = ["a", "c", "f"], ModuleIds = ["caddy", "ddns", "services"];

    // Ohne die Ersetzung von + und Umlauten: das Ergebnis ist JSON fuer die Datenbank und die API, kein HTML
    private static readonly JsonWriterOptions Plain = new() { Encoder = JavaScriptEncoder.UnsafeRelaxedJsonEscaping };

    private static readonly string[] KeyTypes = ["chord", "mod", "text", "action", "seq"];
    private static readonly string[] Scopes = ["both", "desktop", "terminal"];
    private static readonly string[] Schemes = ["auto", "light", "dark"];
    private static readonly string[] Languages = ["de", "en", "system"];

    [GeneratedRegex(@"^#[0-9a-fA-F]{6}$")] private static partial Regex HexColor();
    [GeneratedRegex(@"^[a-z0-9_\-]{1,30}$")] private static partial Regex Token();
    [GeneratedRegex(@"^[0-9A-Za-z_\-]{1,64}$")] private static partial Regex PlaceId();                  // eine Verbindungskennung (UUID) oder "local"

    /// <returns>Der Wert in der Form, in der er gespeichert wird, oder eine Fehlermeldung.</returns>
    public static (string? Json, string? Error) Validate(string key, JsonElement value)
    {
        try
        {
            return key switch
            {
                Keybar => (WriteKeybar(value), null),
                Theme => (WriteTheme(value), null),
                Lang => (WriteLang(value), null),
                Files => (WriteFiles(value), null),
                Appearance => (WriteAppearance(value), null),
                Touch => (WriteTouch(value), null),
                DockPins => (WriteDockPins(value), null),
                DesktopIcons => (WriteDesktopIcons(value), null),
                AppsLibrary => (WriteAppsLibrary(value), null),
                _ => (null, "Unbekannte Einstellung."),
            };
        }
        catch (FormatException e) { return (null, e.Message); }
    }

    private static string Text(JsonElement o, string name, int max, bool required = true)
    {
        if (!o.TryGetProperty(name, out var p) || p.ValueKind != JsonValueKind.String) return required ? throw new FormatException($"Feld {name} fehlt.") : "";
        var s = p.GetString() ?? "";
        if (s.Length > max || s.Any(char.IsControl)) throw new FormatException($"Feld {name} ist ungültig oder zu lang.");
        return s;
    }

    private static string WriteTheme(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Object) throw new FormatException("Thema erwartet ein Objekt.");
        var seed = Text(v, "seed", 7);
        if (seed != "system" && !HexColor().IsMatch(seed)) throw new FormatException("Farbe ungültig (system oder #rrggbb).");
        var scheme = Text(v, "scheme", 5);
        if (!Schemes.Contains(scheme)) throw new FormatException("Helligkeit ungültig.");
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, Plain))
        {
            w.WriteStartObject(); w.WriteString("seed", seed.ToLowerInvariant()); w.WriteString("scheme", scheme); w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static readonly string[] DockModes = ["auto", "always", "toggle"], DockSides = ["bottom", "left", "right"], Sizes = ["s", "m", "l"], IconStyles = ["outline", "filled"];

    /// <summary>
    /// Das Aussehen der Oberflaeche (docs/APPEARANCE.md): Akzentfarbe, Hintergrund, Dock, Symbole. Gespeichert wird nur, was vom Standard abweicht, also darf jedes Feld fehlen.
    /// Hintergrund, Symbol und Farbname je Verbindung sind Namen aus einer festen Familie des Browsers; hier zaehlt nur die Form (kleine Kennung), ein Unbekannter faellt im Browser auf automatisch.
    /// Die Symbole je Verbindung sind auf <see cref="MaxIconOverrides"/> Eintraege begrenzt, die Kennung der Verbindung ist nur eine Zeichenkette (sie gibt nichts frei).
    /// </summary>
    private static string WriteAppearance(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Object) throw new FormatException("Aussehen erwartet ein Objekt.");
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, Plain))
        {
            w.WriteStartObject();
            if (v.TryGetProperty("accent", out var accent) && accent.ValueKind != JsonValueKind.Null)
            {
                var hex = accent.ValueKind == JsonValueKind.String ? accent.GetString() ?? "" : "";
                if (!HexColor().IsMatch(hex)) throw new FormatException("Akzentfarbe ungültig (#rrggbb).");
                w.WriteString("accent", hex.ToLowerInvariant());
            }
            var bg = Text(v, "bg", 30, required: false);
            if (bg.Length > 0) { if (!Token().IsMatch(bg)) throw new FormatException("Hintergrund ungültig."); if (bg != "scene") w.WriteString("bg", bg); }
            // Eigenes Hintergrundbild (docs/SHELL-UMBAU.md Punkt 19): bgv zaehlt die Fassungen (andere Geraete laden neu), dim dunkelt jeden Hintergrund ab (0 bis 60 Prozent)
            if (v.TryGetProperty("bgv", out var bgv) && bgv.ValueKind == JsonValueKind.Number)
            {
                if (!bgv.TryGetInt32(out var version) || version < 0 || version > 1_000_000) throw new FormatException("Version des Hintergrunds ungültig.");
                if (version > 0) w.WriteNumber("bgv", version);
            }
            if (v.TryGetProperty("dim", out var dim) && dim.ValueKind == JsonValueKind.Number)
            {
                if (!dim.TryGetInt32(out var percent) || percent < 0 || percent > 60) throw new FormatException("Abdunkelung ungültig (0 bis 60).");
                if (percent > 0) w.WriteNumber("dim", percent);
            }
            if (v.TryGetProperty("dock", out var dock) && dock.ValueKind == JsonValueKind.Object)
            {
                var mode = OneOf(dock, "mode", DockModes); var size = OneOf(dock, "size", Sizes, "m"); var side = OneOf(dock, "side", DockSides, "bottom");
                var remoteOff = dock.TryGetProperty("remote", out var remote) && remote.ValueKind == JsonValueKind.False;     // Linux-Programme im Dock (docs/DOCK.md), Standard an
                if (mode != "auto" || size != "m" || side != "bottom" || remoteOff)
                {
                    w.WritePropertyName("dock"); w.WriteStartObject();
                    if (mode != "auto") w.WriteString("mode", mode);
                    if (size != "m") w.WriteString("size", size);
                    if (side != "bottom") w.WriteString("side", side);
                    if (remoteOff) w.WriteBoolean("remote", false);
                    w.WriteEndObject();
                }
            }
            if (v.TryGetProperty("icons", out var icons) && icons.ValueKind == JsonValueKind.Object)
            {
                var size = OneOf(icons, "size", Sizes, "m"); var style = OneOf(icons, "style", IconStyles);
                var entries = new List<(string Id, string K, string C)>();
                if (icons.TryGetProperty("over", out var over) && over.ValueKind == JsonValueKind.Object)
                {
                    if (over.EnumerateObject().Count() > MaxIconOverrides) throw new FormatException("Zu viele Symbole.");
                    foreach (var p in over.EnumerateObject())
                    {
                        if (!PlaceId().IsMatch(p.Name) || p.Value.ValueKind != JsonValueKind.Object) continue;
                        var k = Text(p.Value, "k", 30, required: false); var c = Text(p.Value, "c", 30, required: false);
                        if ((k.Length > 0 && !Token().IsMatch(k)) || (c.Length > 0 && !Token().IsMatch(c))) throw new FormatException("Symbol oder Farbe ungültig.");
                        if (k.Length > 0 || c.Length > 0) entries.Add((p.Name, k, c));
                    }
                }
                if (size != "m" || style != IconStyles[0] || entries.Count > 0)
                {
                    w.WritePropertyName("icons"); w.WriteStartObject();
                    if (size != "m") w.WriteString("size", size);
                    if (style != IconStyles[0]) w.WriteString("style", style);
                    if (entries.Count > 0)
                    {
                        w.WritePropertyName("over"); w.WriteStartObject();
                        foreach (var (id, k, c) in entries) { w.WritePropertyName(id); w.WriteStartObject(); if (k.Length > 0) w.WriteString("k", k); if (c.Length > 0) w.WriteString("c", c); w.WriteEndObject(); }
                        w.WriteEndObject();
                    }
                    w.WriteEndObject();
                }
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>
    /// Die angehefteten Linux-Programme im Dock (docs/DOCK.md): { "&lt;Verbindungskennung&gt;": ["chromium.desktop", ...] } in der Reihenfolge der Person.
    /// Eine Kennung ist nur ein Name, den der Agent beim Start wieder prueft; sie gibt nichts frei. Zu viele, zu lange, leere, doppelte oder mit Steuerzeichen: abgelehnt.
    /// </summary>
    private static string WriteDockPins(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Object) throw new FormatException("Angeheftete Programme erwarten ein Objekt.");
        if (v.EnumerateObject().Count() > MaxPinConnections) throw new FormatException("Zu viele Verbindungen mit angehefteten Programmen.");
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, Plain))
        {
            w.WriteStartObject();
            foreach (var conn in v.EnumerateObject())
            {
                if (!PlaceId().IsMatch(conn.Name) || conn.Value.ValueKind != JsonValueKind.Array) throw new FormatException("Verbindung ungültig.");
                if (conn.Value.GetArrayLength() > MaxPinsPerConnection) throw new FormatException("Zu viele angeheftete Programme.");
                if (conn.Value.GetArrayLength() == 0) continue;
                var seen = new HashSet<string>();
                w.WritePropertyName(conn.Name); w.WriteStartArray();
                foreach (var id in conn.Value.EnumerateArray())
                {
                    if (id.ValueKind != JsonValueKind.String || id.GetString() is not { Length: > 0 and <= MaxPinIdLength } s || s.Any(char.IsControl) || !seen.Add(s))
                        throw new FormatException("Programmkennung ungültig.");
                    w.WriteStringValue(s);
                }
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>
    /// Die Symbole auf dem Desktop: { "auto": false (nur wenn aus: neue Verbindungen nicht auf den Desktop), "items": [{ "k": "a" | "c" | "f", "id", "x", "y" }] }.
    /// k: App von JulOS, Verbindung, App der Familie; id nur eine Kennung (sie gibt nichts frei, der Browser prueft, ob es das gibt); x, y die Zelle im Raster.
    /// Zu viele, doppelte, unbekannte Arten, schlechte Kennungen oder Zellen ausserhalb: abgelehnt.
    /// </summary>
    private static string WriteDesktopIcons(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Object) throw new FormatException("Desktop-Symbole erwarten ein Objekt.");
        var autoOff = v.TryGetProperty("auto", out var auto) && auto.ValueKind == JsonValueKind.False;
        var items = v.TryGetProperty("items", out var list) ? list : default;
        if (items.ValueKind != JsonValueKind.Undefined && items.ValueKind != JsonValueKind.Array) throw new FormatException("Desktop-Symbole: items erwartet eine Liste.");
        if (items.ValueKind == JsonValueKind.Array && items.GetArrayLength() > MaxDesktopIcons) throw new FormatException("Zu viele Symbole auf dem Desktop.");
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, Plain))
        {
            w.WriteStartObject();
            if (autoOff) w.WriteBoolean("auto", false);
            w.WritePropertyName("items"); w.WriteStartArray();
            var seen = new HashSet<string>();
            if (items.ValueKind == JsonValueKind.Array)
                foreach (var it in items.EnumerateArray())
                {
                    if (it.ValueKind != JsonValueKind.Object) throw new FormatException("Symbol ungültig.");
                    var k = Text(it, "k", 1); var id = Text(it, "id", 64);
                    if (!IconKinds.Contains(k) || !PlaceId().IsMatch(id) || !seen.Add(k + ":" + id)) throw new FormatException("Symbol ungültig oder doppelt.");
                    var x = Cell(it, "x"); var y = Cell(it, "y");
                    w.WriteStartObject(); w.WriteString("k", k); w.WriteString("id", id); w.WriteNumber("x", x); w.WriteNumber("y", y); w.WriteEndObject();
                }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
    private static int Cell(JsonElement o, string name) =>
        o.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.Number && p.TryGetInt32(out var n) && n >= 0 && n <= MaxIconCell ? n : throw new FormatException($"Feld {name} ist ungültig.");

    /// <summary>
    /// Die App "Apps" je Person: { "family": [Kennungen der hinzugefuegten Apps der Familie], "modulesOff": ["caddy" | "ddns" | "services"], "open": { Kennung: "hub" | "window" } }.
    /// modulesOff blendet ein Modul nur fuer diese Person aus; ob es am Server an ist, bestimmt weiter allein der Server (docs/MODULES.md).
    /// </summary>
    private static string WriteAppsLibrary(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Object) throw new FormatException("Apps erwartet ein Objekt.");
        string[] Ids(string name, int max, Func<string, bool> ok)
        {
            if (!v.TryGetProperty(name, out var a)) return [];
            if (a.ValueKind != JsonValueKind.Array || a.GetArrayLength() > max) throw new FormatException($"Feld {name} ist ungültig oder zu lang.");
            var list = new List<string>();
            foreach (var e in a.EnumerateArray())
            {
                if (e.ValueKind != JsonValueKind.String || e.GetString() is not { } s || !ok(s) || list.Contains(s)) throw new FormatException($"Eintrag in {name} ungültig oder doppelt.");
                list.Add(s);
            }
            return [.. list];
        }
        var family = Ids("family", MaxFamilyApps, s => PlaceId().IsMatch(s));
        var off = Ids("modulesOff", ModuleIds.Length, s => ModuleIds.Contains(s));
        // wie eine App der Familie aufgeht (Punkt 14): "hub" im Fenster von JulOS, "window" im eigenen Browserfenster
        var open = new List<(string Id, string How)>();
        if (v.TryGetProperty("open", out var o))
        {
            if (o.ValueKind != JsonValueKind.Object || o.EnumerateObject().Count() > MaxFamilyApps) throw new FormatException("Feld open ist ungültig oder zu lang.");
            foreach (var p in o.EnumerateObject())
            {
                if (!PlaceId().IsMatch(p.Name) || p.Value.ValueKind != JsonValueKind.String || p.Value.GetString() is not ("hub" or "window")) throw new FormatException("Eintrag in open ungültig.");
                open.Add((p.Name, p.Value.GetString()!));
            }
        }
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, Plain))
        {
            w.WriteStartObject();
            w.WritePropertyName("family"); w.WriteStartArray(); foreach (var f in family) w.WriteStringValue(f); w.WriteEndArray();
            w.WritePropertyName("modulesOff"); w.WriteStartArray(); foreach (var m in off) w.WriteStringValue(m); w.WriteEndArray();
            if (open.Count > 0) { w.WritePropertyName("open"); w.WriteStartObject(); foreach (var (id, how) in open) w.WriteString(id, how); w.WriteEndObject(); }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static readonly string[] FileModes = ["list", "tiles"], FileDensities = ["compact", "comfy"], FileSorts = ["name", "date", "type", "size"], FileDirs = ["asc", "desc"], FileCols = ["name", "date", "type", "size"];

    /// <summary>
    /// Die Ansicht der Dateien-App (Liste oder Kacheln, Dichte, Sortierung, versteckte Dateien, Spaltenbreiten), die angehefteten Ordner und die zugeklappten Knoten der Seitenleiste (docs/FILES-EXPLORER.md).
    /// Ein Pin ist nur ein Ort (Verbindungskennung) und ein Pfad: er gibt keinen Zugriff, jede Anfrage wird wie sonst geprueft.
    /// </summary>
    private static string WriteFiles(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Object) throw new FormatException("Dateien erwartet ein Objekt.");
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, Plain))
        {
            w.WriteStartObject();
            if (v.TryGetProperty("view", out var view) && view.ValueKind == JsonValueKind.Object)
            {
                w.WritePropertyName("view"); w.WriteStartObject();
                w.WriteString("mode", OneOf(view, "mode", FileModes)); w.WriteString("density", OneOf(view, "density", FileDensities));
                w.WriteString("sortCol", OneOf(view, "sortCol", FileSorts)); w.WriteString("sortDir", OneOf(view, "sortDir", FileDirs));
                w.WriteBoolean("showHidden", !view.TryGetProperty("showHidden", out var sh) || sh.ValueKind != JsonValueKind.False);
                if (view.TryGetProperty("cols", out var cols) && cols.ValueKind == JsonValueKind.Object)
                {
                    w.WritePropertyName("cols"); w.WriteStartObject();
                    foreach (var c in FileCols)
                        if (cols.TryGetProperty(c, out var n) && n.ValueKind == JsonValueKind.Number && n.TryGetInt32(out var px)) w.WriteNumber(c, Math.Clamp(px, 60, 800));
                    w.WriteEndObject();
                }
                w.WriteEndObject();
            }
            if (v.TryGetProperty("pins", out var pins) && pins.ValueKind == JsonValueKind.Array)
            {
                if (pins.GetArrayLength() > MaxPins) throw new FormatException("Zu viele angeheftete Ordner.");
                w.WritePropertyName("pins"); w.WriteStartArray();
                var seen = new HashSet<string>();
                foreach (var pin in pins.EnumerateArray())
                {
                    if (pin.ValueKind != JsonValueKind.Object) throw new FormatException("Pin ungültig.");
                    var place = Text(pin, "place", 64); var path = Text(pin, "path", 4096); var name = Text(pin, "name", 255, required: false);
                    if (!PlaceId().IsMatch(place) || path.Length == 0 || !seen.Add(place + "\0" + path)) continue;
                    w.WriteStartObject(); w.WriteString("place", place); w.WriteString("path", path); w.WriteString("name", name); w.WriteEndObject();
                }
                w.WriteEndArray();
            }
            if (v.TryGetProperty("closed", out var closed) && closed.ValueKind == JsonValueKind.Array)
            {
                if (closed.GetArrayLength() > MaxClosed) throw new FormatException("Zu viele Knoten.");
                w.WritePropertyName("closed"); w.WriteStartArray();
                foreach (var id in closed.EnumerateArray())
                {
                    if (id.ValueKind != JsonValueKind.String || id.GetString() is not { Length: > 0 and <= 80 } s || s.Any(char.IsControl)) throw new FormatException("Knoten ungültig.");
                    w.WriteStringValue(s);
                }
                w.WriteEndArray();
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string OneOf(JsonElement o, string name, string[] allowed, string? fallback = null)
    {
        var s = Text(o, name, 12, required: false);
        return allowed.Contains(s) ? s : fallback ?? allowed[0];
    }

    private static readonly string[] TouchModes = ["direct", "pad"], RightClicks = ["hold", "two", "both"], ScrollDirs = ["natural", "classic"], ScrollSpeeds = ["slow", "normal", "fast"];
    private static readonly string[] TouchFlags = ["tapDrag", "fingerDrag", "vibrate", "clipChip"];

    /// <summary>
    /// Die Touch-Bedienung am Handy (docs/TOUCH.md): Modus, Rechtsklick-Methode, Haltedauer (300 bis 1000 ms), Scrollen, Zeigergeschwindigkeit und ein paar Schalter. Gespeichert wird nur, was
    /// gueltig im Wert ist; ein Feld darf fehlen (dann gilt der Standard der Seite), Unbekanntes faellt weg. Die Seite schickt nur Abweichungen vom Standard, ein leeres Objekt heisst "alles Standard".
    /// </summary>
    private static string WriteTouch(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Object) throw new FormatException("Touch erwartet ein Objekt.");
        string? Pick(string name, string[] allowed) => v.TryGetProperty(name, out var p) && p.ValueKind == JsonValueKind.String && p.GetString() is { } s && allowed.Contains(s) ? s : null;
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, Plain))
        {
            w.WriteStartObject();
            if (Pick("mode", TouchModes) is { } mode) w.WriteString("mode", mode);
            if (Pick("rightClick", RightClicks) is { } rc) w.WriteString("rightClick", rc);
            if (Pick("scrollDir", ScrollDirs) is { } sd) w.WriteString("scrollDir", sd);
            if (Pick("scrollSpeed", ScrollSpeeds) is { } ss) w.WriteString("scrollSpeed", ss);
            if (v.TryGetProperty("holdMs", out var hold) && hold.ValueKind == JsonValueKind.Number && hold.TryGetDouble(out var ms2)) w.WriteNumber("holdMs", Math.Clamp((int)Math.Round(ms2 / 50) * 50, 300, 1000));
            if (v.TryGetProperty("padSpeed", out var pad) && pad.ValueKind == JsonValueKind.Number && pad.TryGetDouble(out var speed)) w.WriteNumber("padSpeed", Math.Clamp(Math.Round(speed, 1), 0.6, 3.0));
            foreach (var flag in TouchFlags)
                if (v.TryGetProperty(flag, out var f) && f.ValueKind is JsonValueKind.True or JsonValueKind.False) w.WriteBoolean(flag, f.ValueKind == JsonValueKind.True);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string WriteLang(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Object) throw new FormatException("Sprache erwartet ein Objekt.");
        var lang = Text(v, "lang", 6);
        if (!Languages.Contains(lang)) throw new FormatException("Sprache ungültig (de, en oder system).");
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, Plain)) { w.WriteStartObject(); w.WriteString("lang", lang); w.WriteEndObject(); }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static string WriteKeybar(JsonElement v)
    {
        if (v.ValueKind != JsonValueKind.Object || !v.TryGetProperty("rows", out var rows) || rows.ValueKind != JsonValueKind.Array) throw new FormatException("Tastenleiste erwartet eine Liste von Zeilen.");
        if (rows.GetArrayLength() is < 1 or > MaxRows) throw new FormatException("Zu viele oder keine Zeilen.");
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms, Plain))
        {
            w.WriteStartObject(); w.WritePropertyName("rows"); w.WriteStartArray();
            var ids = new HashSet<string>();
            foreach (var row in rows.EnumerateArray())
            {
                if (row.ValueKind != JsonValueKind.Object) throw new FormatException("Zeile ungültig.");
                var id = Text(row, "id", 30);
                if (!Token().IsMatch(id) || !ids.Add(id)) throw new FormatException("Zeilenkennung ungültig oder doppelt.");
                var title = Text(row, "title", 40);
                var icon = Text(row, "icon", 30, required: false);
                if (icon.Length > 0 && !Token().IsMatch(icon)) throw new FormatException("Symbol ungültig.");
                if (!row.TryGetProperty("items", out var items) || items.ValueKind != JsonValueKind.Array || items.GetArrayLength() > MaxItemsPerRow) throw new FormatException("Tasten ungültig oder zu viele.");
                w.WriteStartObject(); w.WriteString("id", id); w.WriteString("title", title);
                if (icon.Length > 0) w.WriteString("icon", icon);
                if (row.TryGetProperty("fixed", out var fx) && fx.ValueKind == JsonValueKind.True) w.WriteBoolean("fixed", true);
                w.WritePropertyName("items"); w.WriteStartArray();
                foreach (var item in items.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.Object) throw new FormatException("Taste ungültig.");
                    var type = Text(item, "type", 10);
                    if (!KeyTypes.Contains(type)) throw new FormatException("Tastenart ungültig.");
                    var scope = Text(item, "scope", 10, required: false);
                    if (scope.Length > 0 && !Scopes.Contains(scope)) throw new FormatException("Bereich ungültig.");
                    // icon: Name eines Symbols der Oberflaeche; conn: die Verbindung, an die die Taste gebunden ist (nur eine Kennung, sie gibt nichts frei)
                    var icon2 = Text(item, "icon", 30, required: false); var conn = Text(item, "conn", 64, required: false);
                    if ((icon2.Length > 0 && !Token().IsMatch(icon2)) || (conn.Length > 0 && !PlaceId().IsMatch(conn))) throw new FormatException("Symbol oder Verbindung ungültig.");
                    w.WriteStartObject(); w.WriteString("label", Text(item, "label", 24)); w.WriteString("type", type); w.WriteString("value", Text(item, "value", 200));
                    if (scope.Length > 0 && scope != "both") w.WriteString("scope", scope);
                    if (icon2.Length > 0) w.WriteString("icon", icon2);
                    if (conn.Length > 0) w.WriteString("conn", conn);
                    w.WriteEndObject();
                }
                w.WriteEndArray(); w.WriteEndObject();
            }
            w.WriteEndArray(); w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
