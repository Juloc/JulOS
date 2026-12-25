using Base.Service;
using Base.Ui;

namespace JulOS.Hosts;

/// <summary>
/// The list of the person's machines ("Rechner", docs/HOSTS.md): name, whether the agent is online, host name and system, the agent's state with its version and a mark when it is behind the version this server ships (one column), and the last time it was seen. A dense table on a desktop; on a phone the name,
/// the state and the main action. A person sees only their own machines. One service call, one statement.
/// </summary>
[Page("/hosts", Permissions.Session)]
public sealed class HostsPage(ReadHosts read) : Page
{
    private HostList _list = new([], null, 20);

    private static readonly Column<HostView>[] Columns =
    [
        new("host.col.name", static (ref Html h, HostView x) => NameCell(ref h, x)) { Link = static (ref Html h, HostView x) => h.SetUrl(Attr.Href, "/hosts/", x.Id), Wrap = true },
        new("host.col.agent", static (ref Html h, HostView x) => AgentCell(ref h, x)) { Wrap = true },
        new("host.col.seen", static (ref Html h, HostView x) => h.Text(x.Agent is { Online: false, LastSeen: { } at } ? h.When(at) : x.Agent is { Online: true } ? "" : "-")) { From = ColumnFrom.L, PhoneHide = true },
    ];

    // the host name and system stand under the name: a column of their own made the table scroll sideways at 1440 px (user test #8)
    private static void NameCell(ref Html h, HostView x)
    {
        h.Text(x.Name);
        if (System(x) is { Length: > 0 } sys) new Muted(new Text(sys)).Write(ref h);
    }

    internal static string System(HostView x) => string.Join(" · ", new[] { x.Hostname, x.Os }.Where(s => !string.IsNullOrEmpty(s)));

    internal static void State(ref Html h, HostView x)
    {
        if (x.Agent is not { } a) Badge.Write(ref h, "host.state.none", "");
        else Badge.Write(ref h, a.Online ? "host.state.online" : "host.state.offline", a.Online ? "ok" : "");
    }

    // state and version in one cell (user test 2026-12-12, #8: the table scrolled sideways at 1440 px); the version and the "behind" mark only when an agent is paired
    private static void AgentCell(ref Html h, HostView x)
    {
        if (x.Agent is not { } a) { State(ref h, x); return; }
        h.Open(Tag.Span); h.Class("cluster"u8);
        State(ref h, x);
        h.Open(Tag.Span); h.Text(a.Version ?? "?"); h.Close(Tag.Span);
        if (a.Outdated) Badge.Write(ref h, "host.outdated", "wait");
        h.Close(Tag.Span);
    }

    private static void Steps(ref Html h, HostView x)
    {
        RowAction.Link(ref h, "/hosts/", x.Id, "/pair", "host.pair", Ic.Plus, dialog: true);
        RowAction.Link(ref h, "/hosts/", x.Id, "/rename", "host.rename", Ic.Edit, dialog: true);
        RowAction.Link(ref h, "/hosts/", x.Id, "/delete", "host.delete", Ic.Trash, RowKind.Danger, dialog: true);
    }

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("host.title").Sub("host.intro");
        if (_list.Hosts.Count < _list.Max) page.Action(new LinkButton("/hosts/new", "host.add", ButtonKind.Primary) { IconName = Ic.Plus });
        page.Add(new Card("host.title", new Table<HostView>(_list.Hosts, Columns, "host.empty")
        {
            LabelKey = "host.title",
            Empty = new EmptyState(Ic.Monitor, "host.empty", "host.empty_text"),
            // a row opens the machine's own page (UI-22); on a wide table its steps are keys in the row, on a phone they are in the "..." (and the right click); they open as dialogs over this list (P2 to P4)
            Actions = static (ref Html h, HostView x) => Steps(ref h, x),
            RowMenu = new TableMenu<HostView>(static x => x.Id,
                MenuItem.Link("host.pair", "/hosts/{id}/pair", Ic.Plus, dialog: true),
                MenuItem.Link("host.rename", "/hosts/{id}/rename", Ic.Edit, dialog: true),
                MenuItem.Separator(),
                MenuItem.Link("host.delete", "/hosts/{id}/delete", Ic.Trash, danger: true, dialog: true)) { PhoneOnly = true },
        }) { Flush = true });
    }
}
