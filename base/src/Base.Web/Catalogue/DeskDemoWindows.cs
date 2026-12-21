using Base.Ui;

namespace Base.Web.Catalogue;

/// <summary>
/// The content of the demo desk's windows (decision 850): what a Files window and a To-Do window look like when they are made of the kit's own parts: the side list (<c>nav</c>, <c>nav-item</c>), a toolbar with a search field and
/// buttons, tabs, and list rows with a lead. Made-up data only; every word is a text of the <c>deskdemo.*</c> keys, so the window follows the person's language. A real app draws its own window content; this is only for a look at the desk.
/// </summary>
internal static class DeskDemoWindows
{
    private static T W(string key) => new("deskdemo." + key);

    private static string K(string key) => "deskdemo." + key;

    /// <summary>An element with a label by key (<c>aria-label</c>), so the label too is in the person's language; a link (<see cref="Href"/>), the current one (<see cref="Current"/>) or a button.</summary>
    private sealed class Named(Tag tag, string cls, string labelKey, params IComponent[] children) : IComponent
    {
        public string? Href { get; init; }
        public bool Current { get; init; }
        public bool Button { get; init; }

        public void Write(ref Html h)
        {
            h.Open(tag); h.Class(cls); h.AttrT(Attr.AriaLabel, labelKey);
            if (Button) h.Set(Attr.Type, "button");
            if (Href is not null) h.Set(Attr.Href, Href);
            if (Current) h.Set(Attr.AriaCurrent, "page");
            foreach (var c in children) c.Write(ref h);
            h.Close(tag);
        }
    }

    /// <summary>The search field: an icon and an input whose placeholder and label are a text key.</summary>
    private sealed class Find(string key) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Label); h.Class("d-find"); Icon.Write(ref h, Ic.Search);
            h.Open(Tag.Input); h.Set(Attr.Type, "search"); h.AttrT(Attr.Placeholder, key); h.AttrT(Attr.AriaLabel, key);
            h.Close(Tag.Input); h.Close(Tag.Label);
        }
    }

    private static El Side(string current, params (string Icon, string Key)[] places)
    {
        var nav = new El(Tag.Nav).Class("nav");
        foreach (var (icon, key) in places)
        {
            var a = new El(Tag.A, new Icon(icon), new El(Tag.Span, W(key))).Class("nav-item").Set(Attr.Href, "#");
            if (key == current) a.Set(Attr.AriaCurrent, "page");
            nav.Add(a);
        }
        return nav;
    }

    private static El Label(string key) => new El(Tag.Div, W(key)).Class("nav-label");

    private static El Button(string key, string icon, bool primary) => new El(Tag.A, new Icon(icon), new El(Tag.Span, W(key))).Class(primary ? "btn go" : "btn ghost").Set(Attr.Href, "#");

    private static Say Count(string key, int n) => new(K(key), ("n", n.ToString(System.Globalization.CultureInfo.InvariantCulture)));

    private static IComponent Span(string cls, IComponent inner) => new El(Tag.Span, inner).Class(cls);

    /// <summary>The three dots of a row (<c>d-ic</c>): one quiet button.</summary>
    private static IComponent More() => new Named(Tag.Button, "btn ghost d-ic", K("more"), new Icon(Ic.More)) { Button = true };

    /// <summary>A row of Files: the picture, the name, when it changed, the size (a folder has none) and the three dots; the heads of the columns above it have the same widths.</summary>
    private static ListRow Item(string icon, string tone, string name, string when, string? size) => new(new Lead(icon, tone), W(name), null, Span("d-c when", W(when)), Span("d-c size", size is null ? new Text("\u2013") : W(size)), More());

    /// <summary>A Files window: the places at the left with the storage at its foot, the toolbar with the list and tiles switch, the heads of the columns and the rows of a folder.</summary>
    public static IComponent Files() => new El(Tag.Div,
        new El(Tag.Aside, Side("mine", (Ic.Folder, "mine"), (Ic.Clock, "recent"), (Ic.Star, "fav"), (Ic.Inbox, "downloads")), Label("folders"), Side("", (Ic.Folder, "documents"), (Ic.Folder, "pictures"), (Ic.Folder, "projects")), Label("locations"), Side("", (Ic.Disk, "server"), (Ic.Trash, "bin")),
            new El(Tag.Div, new Meter(39, 100) { Bare = true, LabelKey = K("storagename") }, new El(Tag.Span, Count("storage", 39))).Class("d-store")).Class("d-app-side"),
        new El(Tag.Div,
            new El(Tag.Div, new El(Tag.H2, W("mine")), new Find(K("search"))).Class("d-app-head"),
            new El(Tag.Div, Button("newfolder", Ic.Plus, true), Button("sort", Ic.Sort, false),
                new Named(Tag.Nav, "tabbar d-view", K("views"), new Named(Tag.A, "tabbar-item", K("view.list"), new Icon(Ic.List)) { Href = "#", Current = true }, new Named(Tag.A, "tabbar-item", K("view.tiles"), new Icon(Ic.Grid)) { Href = "#" })).Class("d-app-bar"),
            new El(Tag.Div, Span("d-c-name", W("col.name")), Span("d-c when", W("col.when")), Span("d-c size", W("col.size"))).Class("d-cols"),
            new RowList(Item(Ic.Folder, "f", "pictures", "mon", null), Item(Ic.Folder, "f", "documents", "yest", null), Item(Ic.Music, "f", "music", "sun", null), Item(Ic.Folder, "f", "projects", "today", null),
                Item(Ic.Video, "f", "videos", "fri", null), Item(Ic.Disk, "c", "budget", "yest", "s1"), Item(Ic.Image, "c", "sunset", "mon", "s2"), Item(Ic.Draft, "d", "plan", "todaytime", "s3")),
            new El(Tag.Div, Count("count", 8)).Class("d-app-foot")).Class("d-app-main")).Class("d-app");

    /// <summary>A task row: a round tick (ticked when done), the title, the second line and a star.</summary>
    private static ListRow TaskRow(string n, bool done, bool star = false) => new(new El(Tag.Span, done ? new Icon(Ic.Check) : new Text("")).Class(done ? "d-tick on" : "d-tick"), W(n), W(n + "s"),
        new Named(Tag.Button, star ? "btn ghost d-ic d-star on" : "btn ghost d-ic d-star", K("star"), new Icon(Ic.Star)) { Button = true });

    /// <summary>The days of the week of <paramref name="today"/>, Monday first, today chosen; a few days have things due (made-up).</summary>
    public static IReadOnlyList<StripDay> Week(DateOnly today)
    {
        var monday = today.AddDays(-(((int)today.DayOfWeek + 6) % 7));
        var days = new List<StripDay>();
        for (var i = 0; i < 7; i++)
        {
            var d = monday.AddDays(i);
            days.Add(new StripDay(new DayHead(i + 1, d.Day, d == today), i % 3 == 0 ? 1 : i % 3, d == today, "#"));
        }
        return days;
    }

    /// <summary>The week strip with an arrow at each end: the week of today in the person's calendar.</summary>
    private sealed class WeekBar : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Div); h.Class("d-week"u8);
            new Named(Tag.Button, "btn ghost d-ic", K("prevweek"), new Icon(Ic.Left)) { Button = true }.Write(ref h);
            new WeekStrip(K("week"), Week(DateOnly.FromDateTime(h.Context.Now.UtcDateTime))).Write(ref h);
            new Named(Tag.Button, "btn ghost d-ic", K("nextweek"), new Icon(Ic.Right)) { Button = true }.Write(ref h);
            h.Close(Tag.Div);
        }
    }

    /// <summary>The input at the foot of the To-Do window: a round plus and the placeholder.</summary>
    private sealed class AddField(string key) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(Tag.Label); h.Class("d-addbar"u8);
            h.Open(Tag.Span); h.Class("d-plus"u8); Icon.Write(ref h, Ic.Plus); h.Close(Tag.Span);
            h.Open(Tag.Input); h.Set(Attr.Type, "text"); h.AttrT(Attr.Placeholder, key); h.AttrT(Attr.AriaLabel, key); h.Close(Tag.Input);
            h.Close(Tag.Label);
        }
    }

    /// <summary>A To-Do window: tabs, the week, the day's open tasks, the group of the done ones that folds, and the input to add one.</summary>
    public static IComponent Todo() => new El(Tag.Div,
        new El(Tag.Div,
            new Named(Tag.Nav, "tabbar", K("lists"), Tab("inbox", false), Tab("today", true), Tab("next", false), Tab("all", false)),
            new WeekBar(),
            new El(Tag.Div, new El(Tag.H2, W("today")), new El(Tag.Span, new Say(K("openlate"), ("n", "3"), ("m", "1"))).Class("d-app-count")).Class("d-app-head"),
            new RowList(TaskRow("t1", false), TaskRow("t2", false, true), TaskRow("t3", false)),
            new El(Tag.Details, new El(Tag.Summary, new Icon(Ic.Down), new Say(K("done"), ("n", "2"))), new RowList(TaskRow("t4", true), TaskRow("t5", true))).Class("d-doneg").Flag(Attr.Open),
            new AddField(K("add"))).Class("d-app-main")).Class("d-app single");

    private static El Tab(string key, bool current)
    {
        var a = new El(Tag.A, new El(Tag.Span, W(key))).Class("tabbar-item").Set(Attr.Href, "#");
        if (current) a.Set(Attr.AriaCurrent, "page");
        return a;
    }
}
