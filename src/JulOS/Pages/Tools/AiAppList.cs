using Base.Ui;
using JulOS.Ai;

namespace JulOS.Tools;

/// <summary>What the page shows of one app: the app, what it last answered to this page, and whether the last press on it did not go through.</summary>
public sealed record AiRow(AiApp App, AiAnswer Seen, bool Failed = false);

/// <summary>
/// The list of the linked apps with their two AI switches, above what JulOS shows in the area "KI" itself. JulOS keeps no copy of the values: the page carries what the apps answered to it in the hidden field <c>have</c>, so a press changes one row and
/// the count without asking every app again. That field only says what to DRAW; who is changed and whose values are changed is decided by the service from the session.
/// </summary>
public static class AiAppList
{
    public const string HeadPart = "ai-head", ListPart = "ai-list";

    private static readonly string[] Parts = [HeadPart, ListPart];

    // ---- what the page carries from one press to the next

    private static char SightMark(AiSight s) => s switch { AiSight.Ok => 'k', AiSight.Old => 'o', AiSight.NeverOpened => 'n', _ => 's' };

    public static string Have(IReadOnlyList<AiRow> rows) => string.Join(',', rows.Where(r => r.Seen.Sight != AiSight.Waiting).Select(r =>
        $"{r.App.Id:N}:{SightMark(r.Seen.Sight)}{Bit(r.Seen.Ai)}{Bit(r.Seen.Linked)}{Bit(r.Seen.Enabled)}{(r.Seen.Tools is { } t ? Bit(t) : '-')}"));

    private static char Bit(bool on) => on ? '1' : '0';

    public static Dictionary<Guid, AiAnswer> Read(string? have)
    {
        var seen = new Dictionary<Guid, AiAnswer>();
        foreach (var item in (have ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Take(SendAiOrders.MaxOrders))
        {
            if (item.Length != 38 || item[32] != ':' || !Guid.TryParseExact(item[..32], "N", out var id)) continue;
            var sight = item[33] switch { 'k' => AiSight.Ok, 'o' => AiSight.Old, 'n' => AiSight.NeverOpened, 's' => AiSight.Silent, _ => AiSight.Waiting };
            if (sight == AiSight.Waiting) continue;
            seen[id] = new AiAnswer(sight, item[34] == '1', item[35] == '1', item[36] == '1', item[37] == '-' ? null : item[37] == '1');
        }
        return seen;
    }

    // ---- "Alle einschalten" and its way back

    /// <summary>The orders of the one key: every app that answered, but the single one, gets everything it has; an app with nothing to change gets none.</summary>
    public static List<AiPress> AllOn(IReadOnlyList<AiRow> rows) =>
    [
        .. rows.Where(r => !r.App.Single && r.Seen.Sight == AiSight.Ok && (r.Seen.Ai && !r.Seen.Enabled || r.Seen.Tools == false))
            .Select(r => new AiPress(r.App.Id, r.Seen.Ai ? true : null, r.Seen.Tools is null ? null : true)),
    ];

    /// <summary>What <see cref="AllOn"/> found, for "Rückgängig" (the values of the apps it asked to change).</summary>
    public static string Undo(IReadOnlyList<AiPress> orders, IReadOnlyList<AiRow> before) => string.Join(',', orders.Select(o =>
    {
        var was = before.First(r => r.App.Id == o.App).Seen;
        return $"{o.App:N}:{(o.Enabled is null ? '-' : Bit(was.Enabled))}{(o.Tools is null ? '-' : Bit(was.Tools == true))}";
    }));

    public static List<AiPress> ReadUndo(string? undo)
    {
        var orders = new List<AiPress>();
        foreach (var item in (undo ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries).Take(SendAiOrders.MaxOrders))
        {
            if (item.Length != 35 || item[32] != ':' || !Guid.TryParseExact(item[..32], "N", out var id)) continue;
            var order = new AiPress(id, Value(item[33]), Value(item[34]));
            if (order.Enabled is not null || order.Tools is not null) orders.Add(order);
        }
        return orders;

        static bool? Value(char c) => c switch { '1' => true, '0' => false, _ => null };
    }

    // ---- the parts

    private static El Box(string cls, params IComponent[] children) => new El(Tag.Div, children).Class(cls);

    private static Form Press(string what, string have, params IComponent[] more) => Made(false, what, have, more);

    private static Form Made(bool auto, string what, string have, IComponent[] more) =>
        new(CardChoicePage.Address, [new HiddenField("do", what), new HiddenField("have", have), .. more]) { Layout = "", SwapParts = Parts, Autosave = auto };

    /// <summary>The sentence, the one key for all, its way back and the count.</summary>
    public static IComponent Head(IReadOnlyList<AiRow> rows, string? undo)
    {
        var waiting = rows.Any(r => r.Seen.Sight == AiSight.Waiting);
        var nothing = !waiting && AllOn(rows).Count == 0;
        // "Alle an" only when something answered that the key would take; else the key just has nothing to do
        var done = nothing && rows.Any(r => !r.App.Single && r.Seen.Sight == AiSight.Ok);
        var have = Have(rows);
        var keys = new List<IComponent>
        {
            Press("alle", have, new Button(done ? "aiapps.all_done" : "aiapps.all", ButtonKind.Primary) { IconName = "check-all", Disabled = waiting || nothing }),
        };
        if (undo is { Length: > 0 }) keys.Add(Press("zurueck", have, new HiddenField("undo", undo), new Button("aiapps.undo", ButtonKind.Quiet) { IconName = Ic.Undo }));
        var uses = rows.Count(r => r.Seen is { Sight: AiSight.Ok, Ai: true, Linked: true, Enabled: true });
        keys.Add(Box("ki-zahl", waiting ? new T("aiapps.waiting") : new Say("aiapps.count", ("n", uses.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("of", rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture)))));
        return new SwapPart(HeadPart, new Card(null, new El(Tag.P, new T("aiapps.what")).Class("ki-satz"), Box("ki-tasten", [.. keys])));
    }

    private sealed record Line(AiRow Row, string Have);

    public static IComponent List(IReadOnlyList<AiRow> rows)
    {
        var have = Have(rows);
        var table = new Table<Line>([.. rows.Select(r => new Line(r, have))],
        [
            new("aiapps.app", static (ref Html h, Line l) => Name(l).Write(ref h)) { Wrap = true },
            new("aiapps.use", static (ref Html h, Line l) => Use(l).Write(ref h)) { OwnLine = true, Width = ColumnWidth.Medium },
            new("aiapps.tools", static (ref Html h, Line l) => Tools(l).Write(ref h)) { OwnLine = true, Width = ColumnWidth.Medium },
        ], "aiapps.none");
        return new SwapPart(ListPart, Box("ki-liste", table));
    }

    private static string? Note(AiRow r) => r.Failed ? "aiapps.failed" : r.Seen.Sight switch
    {
        AiSight.Silent => "aiapps.silent",
        AiSight.Old => "aiapps.old",
        AiSight.NeverOpened => "aiapps.never",
        AiSight.Ok when !r.Seen.Ai && r.Seen.Tools is null => "aiapps.nothing",
        _ => r.App.Single ? "aiapps.single" : null,
    };

    private static IComponent Name(Line l)
    {
        var r = l.Row;
        var words = new List<IComponent> { new El(Tag.Strong, new Text(r.App.Name)) };
        if (Note(r) is { } note) words.Add(NoSwitch(r.Seen) ? new El(Tag.Span, Small(r, note)).Class("ki-breit") : Small(r, note));
        var cell = new List<IComponent> { new AppLead(r.App.Name) { Image = r.App.Picture }, Box("ki-name", [.. words]) };
        if (r.Seen.Sight == AiSight.Silent) cell.Add(Again(l, "aiapps.again"));
        if (r.Seen.Sight == AiSight.NeverOpened) cell.Add(Ask(l, r.App.Origin + "/", "aiapps.open", Ic.Window));
        return Box("ki-app", [.. cell]);
    }

    private static IComponent Again(Line l, string key) =>
        Press("nochmal", l.Have, new HiddenField("app", l.Row.App.Id.ToString("D")), new Button(key, ButtonKind.Tonal) { IconName = "refresh", Size = ButtonSize.Small });

    /// <summary>A key that leads to the app, in a window of the desk or a tab of its own, and asks the row again when the person is back (AiApps.js; without script the small form beside it).</summary>
    private static IComponent Ask(Line l, string address, string key, string icon) => new El(Tag.Div,
        new LinkButton(address, key, ButtonKind.Tonal) { IconName = icon, Size = ButtonSize.Small, NewTab = true, InDesk = true },
        new El(Tag.Noscript, Again(l, "aiapps.again")),
        new El(Tag.Div, Again(l, "aiapps.again")).Class("ki-zurueck")).Class("ki-frage").Set(Attr.Data("ai-ask"), "");

    // While an app is asked, each row keeps the lines of both switches, so nothing moves before the answers (SHELL-02). Once it answered, a switch that is not there takes no line in a narrow table (ki-leer); in a row without any switch the note
    // stands in the one line that is left (ki-schmal), so the row loses one line and no more.
    private static IComponent Use(Line l)
    {
        var (app, seen) = (l.Row.App, l.Row.Seen);
        if (seen.Sight == AiSight.Waiting) return Box("ki-feld", new Muted("aiapps.waiting"));
        if (NoSwitch(seen)) return Note(l.Row) is { } note ? Box("ki-feld ki-schmal", Small(l.Row, note)) : Box("ki-feld ki-leer");
        if (!seen.Ai) return Box("ki-feld ki-leer");
        if (!seen.Linked) return Box("ki-feld", Ask(l, app.Origin + AiPaths.AppAllowPath, "aiapps.allow", Ic.Key));
        return Box("ki-feld", Switch(l, "use", "aiapps.use", seen.Enabled));
    }

    private static IComponent Tools(Line l) => l.Row.Seen switch
    {
        { Sight: AiSight.Waiting } => Box("ki-feld"),
        { Sight: AiSight.Ok, Tools: { } may } => Box("ki-feld", Switch(l, "tun", "aiapps.tools", may)),
        _ => Box("ki-feld ki-leer"),
    };

    private static bool NoSwitch(AiAnswer seen) => seen.Sight is AiSight.Silent or AiSight.Old or AiSight.NeverOpened || seen is { Sight: AiSight.Ok, Ai: false, Tools: null };

    private static IComponent Small(AiRow r, string note) => new El(Tag.Small, new T(note)).Class(r.Failed || r.Seen.Sight == AiSight.Silent ? "ki-weg" : "field-hint");

    /// <summary>A switch that saves by itself; the box is drawn from what the app answered, never from what was posted.</summary>
    private static IComponent Switch(Line l, string was, string label, bool on) =>
        Made(true, "set", l.Have,
        [
            new HiddenField("app", l.Row.App.Id.ToString("D")), new HiddenField("was", was),
            new FormSwitch("an", label, FormState.New(), on),
        ]);
}
