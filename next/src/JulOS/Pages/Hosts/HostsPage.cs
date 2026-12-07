using Base.Service;
using Base.Ui;

namespace JulOS.Hosts;

/// <summary>
/// The list of the person's machines ("Rechner", docs/HOSTS.md): name, whether the agent is online, host name and system, the agent's version with the last time it was seen and a mark when it is behind the version this server ships. A dense table on a desktop; on a phone the name,
/// the state and the main action. A person sees only their own machines. One service call, one statement.
/// </summary>
[Page("/hosts", Permissions.Session)]
public sealed class HostsPage(ReadHosts read) : Page
{
    private HostList _list = new([], null, 20);

    private static readonly Column<HostView>[] Columns =
    [
        new("host.col.name", static (ref Html h, HostView x) => h.Text(x.Name)) { Link = static (ref Html h, HostView x) => h.SetUrl(Attr.Href, "/hosts/", x.Id), Wrap = true },
        new("host.col.agent", static (ref Html h, HostView x) => State(ref h, x)),
        new("host.col.system", static (ref Html h, HostView x) => h.Text(System(x))) { From = ColumnFrom.M, PhoneHide = true, Wrap = true },
        new("host.col.version", static (ref Html h, HostView x) => Version(ref h, x)) { From = ColumnFrom.L, PhoneHide = true },
        new("host.col.seen", static (ref Html h, HostView x) => h.Text(x.Agent is { Online: false, LastSeen: { } at } ? h.When(at) : x.Agent is { Online: true } ? "" : "-")) { From = ColumnFrom.L, PhoneHide = true },
    ];

    internal static string System(HostView x) => string.Join(" · ", new[] { x.Hostname, x.Os }.Where(s => !string.IsNullOrEmpty(s)));

    internal static void State(ref Html h, HostView x)
    {
        if (x.Agent is not { } a) Badge.Write(ref h, "host.state.none", "");
        else Badge.Write(ref h, a.Online ? "host.state.online" : "host.state.offline", a.Online ? "ok" : "");
    }

    private static void Version(ref Html h, HostView x)
    {
        if (x.Agent is not { } a) { h.Text("-"); return; }
        h.Text(a.Version ?? "?");
        if (a.Outdated) { h.Text(" "); Badge.Write(ref h, "host.outdated", "wait"); }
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
            Actions = static (ref Html h, HostView x) =>
            {
                RowAction.Link(ref h, "/hosts/", x.Id, "/pair", "host.pair", Ic.Plus, x.Agent is null ? RowKind.Main : RowKind.Quiet);
                RowAction.Link(ref h, "/hosts/", x.Id, "/rename", "host.rename", Ic.Edit, RowKind.Quiet);
                RowAction.Link(ref h, "/hosts/", x.Id, "/delete", "host.delete", Ic.Trash, RowKind.Danger);
            },
        }) { Flush = true });
    }
}
