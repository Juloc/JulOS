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

    /// <summary>An element with a label by key (<c>aria-label</c>), so the label too is in the person's language.</summary>
    private sealed class Named(Tag tag, string cls, string labelKey, params IComponent[] children) : IComponent
    {
        public void Write(ref Html h)
        {
            h.Open(tag); h.Class(cls); h.AttrT(Attr.AriaLabel, labelKey);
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

    private static ListRow Item(string icon, string tone, string name, string when, IComponent size) => new(new Lead(icon, tone), W(name), W(when), size);

    /// <summary>A Files window: the places at the left, the toolbar and the rows of a folder.</summary>
    public static IComponent Files() => new El(Tag.Div,
        new El(Tag.Aside, Side("mine", (Ic.Folder, "mine"), (Ic.Clock, "recent"), (Ic.Star, "fav"), (Ic.Inbox, "downloads")), Label("folders"), Side("", (Ic.Folder, "documents"), (Ic.Folder, "pictures"), (Ic.Folder, "projects")), Label("locations"), Side("", (Ic.Disk, "server"), (Ic.Trash, "bin"))).Class("d-app-side"),
        new El(Tag.Div,
            new El(Tag.Div, new El(Tag.H2, W("mine")), new Find(K("search"))).Class("d-app-head"),
            new El(Tag.Div, Button("newfolder", Ic.Plus, true), Button("sort", Ic.Sort, false)).Class("d-app-bar"),
            new RowList(Item(Ic.Folder, "f", "pictures", "mon", Count("items", 6)), Item(Ic.Folder, "f", "documents", "yest", Count("items", 12)), Item(Ic.Music, "f", "music", "sun", Count("items", 48)), Item(Ic.Folder, "f", "projects", "today", Count("items", 3)),
                Item(Ic.Video, "f", "videos", "fri", Count("items", 9)), Item(Ic.Disk, "c", "budget", "yest", W("s1")), Item(Ic.Image, "c", "sunset", "mon", W("s2")), Item(Ic.Draft, "d", "plan", "todaytime", W("s3"))),
            new El(Tag.Div, Count("count", 8)).Class("d-app-foot")).Class("d-app-main")).Class("d-app");

    private static ListRow TaskRow(string n, bool done) => new(new Lead(Ic.Check, done ? "c" : null), W(n), W(n + "s"));

    /// <summary>A To-Do window: tabs over the day's list, the open tasks, then the done ones.</summary>
    public static IComponent Todo() => new El(Tag.Div,
        new El(Tag.Div,
            new Named(Tag.Nav, "tabbar", K("lists"), Tab("inbox", false), Tab("today", true), Tab("next", false), Tab("all", false)),
            new El(Tag.Div, new El(Tag.H2, W("today")), new El(Tag.Span, Count("open", 3)).Class("d-app-count")).Class("d-app-head"),
            new RowList(TaskRow("t1", false), TaskRow("t2", false), TaskRow("t3", false), TaskRow("t4", true), TaskRow("t5", true)),
            new El(Tag.Div, Button("add", Ic.Plus, true)).Class("d-app-bar")).Class("d-app-main")).Class("d-app single");

    private static El Tab(string key, bool current)
    {
        var a = new El(Tag.A, new El(Tag.Span, W(key))).Class("tabbar-item").Set(Attr.Href, "#");
        if (current) a.Set(Attr.AriaCurrent, "page");
        return a;
    }
}
