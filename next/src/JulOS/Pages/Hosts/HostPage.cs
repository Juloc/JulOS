using Base.Service;
using Base.Ui;

namespace JulOS.Hosts;

/// <summary>
/// One machine (docs/HOSTS.md): what is known of it and its agent (state, version, kind, what the agent can do, last seen), and the steps: pair or pair again, update the agent when it is connected and behind, the switch "update by itself when it connects", remove the agent,
/// rename and delete. The updates and the switch are posts of this page with a field <c>do</c>; every step with a loss has its own question page. Works without script (PAGE-01). One service call.
/// </summary>
[Page("/hosts/{id:guid}", Permissions.Session, MaxBody = 4096)]
public sealed class HostPage(ReadHost read, UpdateAgent update, SetAgentAutoUpdate auto) : Page
{
    private HostView _host = default!;

    private static Guid IdOf(PageContext c) => c.RouteGuid("id") ?? Guid.Empty;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, IdOf(c));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _host = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var id = IdOf(c);
        switch (form.Get("do"))
        {
            case "update":
                var updated = await c.Run(update, id);
                return updated.Ok ? PageResult.Redirect($"/hosts/{id}", "host.update_sent") : PageResult.Again(updated.Error!);
            case "auto_on" or "auto_off":
                var set = await c.Run(auto, new AgentAutoUpdate(id, form.Get("do") == "auto_on"));
                return set.Ok ? PageResult.Redirect($"/hosts/{id}", "host.saved") : PageResult.Again(set.Error!);
            default:
                return PageResult.Redirect($"/hosts/{id}", "host.saved");
        }
    }

    private static string Kind(string kind) => kind == "host" ? "host.kind.host" : "host.kind.desktop";

    public override void Define(PageBody page)
    {
        var id = _host.Id;
        page.TitleOf(_host.Name).Back("/hosts")
            .Action(new LinkButton($"/hosts/{id}/pair", "host.pair", _host.Agent is null ? ButtonKind.Primary : ButtonKind.Outline) { IconName = Ic.Plus })
            .Action(new LinkButton($"/hosts/{id}/rename", "host.rename", ButtonKind.Outline) { IconName = Ic.Edit })
            .Action(new LinkButton($"/hosts/{id}/delete", "host.delete", ButtonKind.Quiet) { IconName = Ic.Trash });
        page.Add(new ProblemNotice(Form.Problem));
        var system = HostsPage.System(_host);
        if (_host.Agent is not { } a)
        {
            page.Add(new Card("host.agent", new Notice("info", new T("host.no_agent")), new Facts(("host.col.system", new Text(system.Length > 0 ? system : "-")))));
            return;
        }
        page.Add(new Card("host.agent",
            new Facts(
                ("host.col.agent", new T(a.Online ? "host.state.online" : "host.state.offline")),
                ("host.col.system", new Text(system.Length > 0 ? system : "-")),
                ("host.col.version", new Text(a.Version ?? "?")),
                ("host.kind", new T(Kind(a.Kind))),
                ("host.caps", new Text(a.Caps.Count > 0 ? string.Join(", ", a.Caps) : "-")),
                ("host.col.seen", a.LastSeen is { } at ? new SayAt("host.seen_at", "date", at) : new Text("-")))));
        if (a.Outdated) page.Add(new Notice("warn", new T(a.CanUpdate ? "host.outdated_can" : "host.outdated_old")));
        page.Add(new Card("host.agent_steps",
            new El(Tag.Div,
                new PostButton($"/hosts/{id}", "host.update") { Kind = ButtonKind.Outline, Mini = false, IconName = Ic.Refresh, Fields = [("do", "update")] },
                new PostButton($"/hosts/{id}", a.AutoUpdate ? "host.auto_off" : "host.auto_on") { Kind = ButtonKind.Outline, Mini = false, Fields = [("do", a.AutoUpdate ? "auto_off" : "auto_on")] },
                new LinkButton($"/hosts/{id}/agent/remove", "host.agent_remove", ButtonKind.Quiet) { IconName = Ic.Trash }).Class("cluster"),
            new Muted(new T(a.AutoUpdate ? "host.auto_on_hint" : "host.auto_off_hint"))));
    }
}
