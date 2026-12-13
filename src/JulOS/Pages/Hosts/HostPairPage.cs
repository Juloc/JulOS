using Base.Service;
using Base.Ui;

namespace JulOS.Hosts;

/// <summary>
/// "Agent koppeln": the post makes an enrolment code for the machine and answers with the page that shows the ONE command ONCE (the answer to the post, never to a visit and never after a redirect, so nothing keeps it). The code is valid for 10 minutes and works once; a
/// newer code ends an older one. The command downloads the installer from this server into a file and starts it with sudo; the sudo password is typed by the person in their own terminal, JulOS never sees it.
/// </summary>
[Page("/hosts/{id:guid}/pair", Permissions.Session, MaxBody = 4096)]
public sealed class HostPairPage(ReadHost read, MakeAgentCode make) : Page
{
    private HostView _host = default!;
    private AgentCodeMade? _made;
    private bool _fromHost;

    private static Guid IdOf(PageContext c) => c.RouteGuid("id") ?? Guid.Empty;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, IdOf(c));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _host = result.Value;
        _fromHost = HostFrom.Is(c);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(make, new AgentCodeAsk(IdOf(c), c.Origin));
        if (!result.Ok) return PageResult.Again(result.Error!);
        _made = result.Value;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        if (_made is { } made) { Result(page, made); return; }
        page.Title("host.pair").AddDialog(new ConfirmDialog("host.pair",
            [new Muted(new El(Tag.Strong, new Text(_host.Name))), new Muted(_host.Agent is null ? "host.pair_text" : "host.pair_again_text")],
            "host.pair_go", $"/hosts/{_host.Id}/pair{HostFrom.Query(_fromHost)}", HostFrom.Back(_host.Id, _fromHost), danger: false, icon: Ic.Plus, problem: Form.Problem));
    }

    /// <summary>The dialog that shows the codes and the command once; also the answer of "Add machine" (one step, user test 2026-12-12, #19).</summary>
    internal static void Result(PageBody page, AgentCodeMade made) =>
        page.Title("host.pair_made").AddDialog(new DialogCard("host.pair_made", $"/hosts/{made.HostId}",
            [
                new Notice("warn", new T("host.code_once")),
                new Facts(("host.col.name", new Text(made.HostName)), ("host.code", new CopyText(made.Code)), ("host.command", new CopyText(made.Command)), ("host.code_until", new SayAt("host.code_until_at", "date", made.ExpiresAt))),
                new Muted(new T("host.command_note")),
            ],
            [], [new LinkButton($"/hosts/{made.HostId}", "host.done", ButtonKind.Primary) { IconName = Ic.Check }]));
}
