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
        var count = new Muted(waiting ? new T("aiapps.waiting") : new Say("aiapps.count", ("n", uses.ToString(System.Globalization.CultureInfo.InvariantCulture)), ("of", rows.Count.ToString(System.Globalization.CultureInfo.InvariantCulture))));
        return new SwapPart(HeadPart, new Card(null, JulOS.Google.GooglePage.Spaced(new El(Tag.P, new T("aiapps.what")), new El(Tag.Div, new El(Tag.Div, [.. keys]).Class("cluster"), count).Class("cluster between"))));
    }

    /// <summary>
    /// One row per app (the base's <see cref="SwitchTable"/>). What the server wrote keeps its place when the answers come (decision 878): every row has a note under the name, two switches from the first byte, pale and disabled until the app is
    /// known to have them, and the room of the "Try again" key, which is seen only in the row of an app that did not answer. An answer changes words, colour and switches where they stand.
    /// </summary>
    public static IComponent List(IReadOnlyList<AiRow> rows, bool hasAi = true)
    {
        var have = Have(rows);
        return new SwapPart(ListPart, new SwitchTable("aiapps.app", ["aiapps.use", "aiapps.tools"], [.. rows.Select(r => Row(r, have, hasAi))], "aiapps.none"));
    }

    private static SwitchRow Row(AiRow r, string have, bool hasAi)
    {
        var (app, seen) = (r.App, r.Seen);
        // no AI app connected to JulOS: "Allow AI" would lead to a yes that gives nothing, so the row says why instead
        var noAi = !hasAi && seen is { Sight: AiSight.Ok, Ai: true, Linked: false };
        var note = r.Failed ? "aiapps.failed" : seen.Sight switch
        {
            AiSight.Silent => "aiapps.silent",
            AiSight.Old => "aiapps.old",
            AiSight.NeverOpened => "aiapps.never",
            AiSight.Ok when !seen.Ai && seen.Tools is null => "aiapps.nothing",
            _ when noAi => "aiapps.no_ai",
            _ => app.Single ? "aiapps.single" : seen.Sight == AiSight.Waiting ? "aiapps.waiting" : "aiapps.answered",
        };
        SwitchCell[] cells = seen.Sight != AiSight.Ok ? [SwitchCell.Pale, SwitchCell.Pale] :
        [
            !seen.Ai || noAi ? SwitchCell.Pale
                : !seen.Linked ? SwitchCell.Key(Ask(r, have, app.Origin + AiPaths.AppAllowPath, "aiapps.allow", Ic.Key))
                : SwitchCell.Switch(Switch(r, have, "use", "aiapps.use", seen.Enabled)),
            seen.Tools is { } may ? SwitchCell.Switch(Switch(r, have, "tun", "aiapps.tools", may)) : SwitchCell.Pale,
        ];
        return new SwitchRow(app.Name, cells)
        {
            Image = app.Picture,
            NoteKey = note,
            Danger = r.Failed || seen.Sight == AiSight.Silent,
            Key = seen.Sight == AiSight.NeverOpened ? Ask(r, have, app.Origin + "/", "aiapps.open", Ic.Window) : RowKey(r, have),
        };
    }

    private static IComponent Again(AiRow r, string have) =>
        Press("nochmal", have, new HiddenField("app", r.App.Id.ToString("D")), new Button("aiapps.again", ButtonKind.Tonal) { IconName = "refresh", Size = ButtonSize.Small });

    /// <summary>The room of the key beside the name. Every row has it from the start; only an app that did not answer shows the key (invisible it takes no focus and is not read out).</summary>
    private static IComponent RowKey(AiRow r, string have)
    {
        var room = new El(Tag.Div, Again(r, have));
        return r.Seen.Sight == AiSight.Silent ? room : room.Class("ai-nokey");
    }

    /// <summary>A key that leads to the app, in a window of the desk or a tab of its own, and asks the row again when the person is back (AiApps.js; without script the small form beside it).</summary>
    private static IComponent Ask(AiRow r, string have, string address, string key, string icon) => new El(Tag.Div,
        new LinkButton(address, key, ButtonKind.Tonal) { IconName = icon, Size = ButtonSize.Small, NewTab = true, InDesk = true },
        new El(Tag.Noscript, Again(r, have)),
        new El(Tag.Div, Again(r, have)).Set(Attr.Hidden, "").Set(Attr.Data("ai-back"), "")).Set(Attr.Data("ai-ask"), "");

    /// <summary>A switch that saves by itself; the box is drawn from what the app answered, never from what was posted.</summary>
    private static IComponent Switch(AiRow r, string have, string was, string label, bool on) =>
        Made(true, "set", have,
        [
            new HiddenField("app", r.App.Id.ToString("D")), new HiddenField("was", was),
            new FormSwitch("an", label, FormState.New(), on),
        ]);
}
