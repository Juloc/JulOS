using Base.Service;
using Base.Ui;
using JulOS.Hosts;
using JulOS.Tools;

namespace JulOS.Desktop;

/// <summary>
/// JulOS's own widgets for the desk (step 5d, decision 69; "A widget for the desk" of base/GUIDE.md): small numbers of what the person has to look at, each a bare page at <c>/widgets/&lt;name&gt;</c> that the desk shows in a frame of the exact tile size. They are declared once in
/// <c>BaseAppOptions.Widgets</c> (<see cref="Declared"/>) and read the person's OWN rows through the services of the pages they stand for. The tile is its own frame: the person's session is the proof, no link inside it (a link in a frame would lead the frame).
/// </summary>
public static class DeskWidgets
{
    public static IReadOnlyList<Base.Web.Desk.WidgetInfo> Declared { get; } =
    [
        new("approvals", new Base.Core.Localized("AI approvals", "KI-Freigaben"), [WidgetSize.Small, WidgetSize.Wide], "/widgets/approvals", Permissions.Session),
        new("hosts", new Base.Core.Localized("Machines", "Rechner"), [WidgetSize.Small, WidgetSize.Large], "/widgets/hosts", Permissions.Session),
    ];

    /// <summary>A big number with its label under it (the kit's <c>d-big</c>).</summary>
    internal static IComponent Big(int value, string labelKey) => new El(Tag.Div, new El(Tag.B, new Text(value.ToString(System.Globalization.CultureInfo.CurrentCulture))), new El(Tag.Span, new T(labelKey))).Class("d-big");
}

/// <summary>How many requests of an AI wait for the person's yes (the number of <c>/approvals</c>); the wide tile also says how many have been answered and are still to be used. One service call, the person's own rows.</summary>
[Part("/widgets/approvals", Permissions.Session)]
public sealed class ApprovalsWidget(ReadApprovals read) : Widget
{
    private int _waiting, _approved;

    protected override IReadOnlyList<string> Sizes => [WidgetSize.Small, WidgetSize.Wide];

    protected override async ValueTask LoadData(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _waiting = result.Value.Open.Count(a => a.State == "waiting");
        _approved = result.Value.Open.Count(a => a.State == "approved");
    }

    protected override IComponent Content(string size) => size == WidgetSize.Small
        ? DeskWidgets.Big(_waiting, "widget.approvals.waiting")
        : new El(Tag.Div, DeskWidgets.Big(_waiting, "widget.approvals.waiting"), new Muted(new Say("widget.approvals.approved", ("n", _approved.ToString(System.Globalization.CultureInfo.CurrentCulture)))));
}

/// <summary>The person's machines: how many have an agent online (the number of <c>/hosts</c>); the large tile lists the first machines with their state. One service call, the person's own rows.</summary>
[Part("/widgets/hosts", Permissions.Session)]
public sealed class HostsWidget(ReadHosts read) : Widget
{
    private const int Listed = 5;
    private IReadOnlyList<HostView> _hosts = [];

    protected override IReadOnlyList<string> Sizes => [WidgetSize.Small, WidgetSize.Large];

    protected override async ValueTask LoadData(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _hosts = result.Value.Hosts;
    }

    private static string State(HostView h) => h.Agent is null ? "host.state.none" : h.Agent.Online ? "host.state.online" : "host.state.offline";

    protected override IComponent Content(string size) => size == WidgetSize.Small
        ? DeskWidgets.Big(_hosts.Count(h => h.Agent is { Online: true }), "widget.hosts.online")
        : new RowList(_hosts.Take(Listed).Select(h => (IComponent)new ListRow(null, new Text(h.Name), new T(State(h))))) { Variant = ListVariant.Dense };
}
