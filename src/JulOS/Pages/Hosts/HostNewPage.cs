using Base.Service;
using Base.Ui;

namespace JulOS.Hosts;

/// <summary>Adds a machine by name (1 to 60 characters, a person may have 20). The agent is set up afterwards ("Agent koppeln"). The field has no maxlength: a browser would cut a long name silently (user test 2026-12-12, #13); the hint names the limit and the server names the wrong field (FORM-02).</summary>
[Page("/hosts/new", Permissions.Session, MaxBody = 4096)]
public sealed class HostNewPage(AddHost add, MakeAgentCode make) : Page
{
    private AgentCodeMade? _made;

    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(add, form.Get("name"));
        if (!result.Ok) return PageResult.Again(result.Error!);
        // one step: the codes and the command at once, as the answer to this post (never after a redirect, so nothing keeps them); /hosts/<id>/pair stays for machines added earlier
        var made = await c.Run(make, new AgentCodeAsk(result.Value, c.Origin));
        if (!made.Ok) return PageResult.Redirect($"/hosts/{result.Value}/pair", "host.added");
        _made = made.Value;
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        if (_made is { } made) { HostPairPage.Result(page, made); return; }
        const string id = "host-new-form";
        page.Title("host.add").AddDialog(new DialogCard("host.add", "/hosts",
            [new ProblemNotice(Form.Problem), new Form("/hosts/new", new FormControl("name", "host.name", Form, start: "").Hint("host.name_hint", ("max", HostRules.MaxName)).Hints("off").Required().Autofocus()) { Id = id }],
            [], [new LinkButton("/hosts", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("host.add_go") { FormId = id, IconName = Ic.Plus }]));
    }
}

/// <summary>Renames a machine: the same field with the name it has now.</summary>
[Page("/hosts/{id:guid}/rename", Permissions.Session, MaxBody = 4096)]
public sealed class HostRenamePage(ReadHost read, RenameHost rename) : Page
{
    private HostView _host = default!;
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
        var result = await c.Run(rename, new HostRename(IdOf(c), form.Get("name")));
        return result.Ok ? PageResult.Redirect(HostFrom.Back(IdOf(c), HostFrom.Is(c)), "host.renamed") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "host-rename-form";
        var back = HostFrom.Back(_host.Id, _fromHost);
        page.Title("host.rename").AddDialog(new DialogCard("host.rename", back,
            [new ProblemNotice(Form.Problem), new Form($"/hosts/{_host.Id}/rename{HostFrom.Query(_fromHost)}", new FormControl("name", "host.name", Form, start: _host.Name).Hint("host.name_hint", ("max", HostRules.MaxName)).Hints("off").Required().Autofocus()) { Id = id }],
            [], [new LinkButton(back, "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save") { FormId = id, IconName = Ic.Check }]));
    }
}

/// <summary>The question before a machine is deleted: its agent goes with it and a running link is closed, so the agent cannot come back with its old token.</summary>
[Page("/hosts/{id:guid}/delete", Permissions.Session, MaxBody = 4096)]
public sealed class HostDeletePage(ReadHost read, DeleteHost delete) : Page
{
    private HostView _host = default!;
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
        var result = await c.Run(delete, IdOf(c));          // the machine is gone afterwards: the list is the right place to land, from wherever the question was asked
        return result.Ok ? PageResult.Redirect("/hosts", "host.deleted") : PageResult.Again(result.Error!);
    }

    /// <summary>A confirm that names the machine in its title (Confirm.TitleValues), not a bin: deleting a machine ends the pairing of its agents, which cannot be undone well (decision of night 12 Dec).</summary>
    public override void Define(PageBody page) =>
        page.Title("host.delete_title").AddDialog(new Confirm("host.delete_title", _host.Agent is null ? "host.delete_text_none" : "host.delete_text", null, null, "host.delete_go", $"/hosts/{_host.Id}/delete", HostFrom.Back(_host.Id, _fromHost)) { IconName = Ic.Trash, TitleValues = [("name", _host.Name)] });
}

/// <summary>The question before an agent is removed: its token stops at once and its link closes; the machine stays in the list and can be paired again.</summary>
[Page("/hosts/{id:guid}/agent/remove", Permissions.Session, MaxBody = 4096)]
public sealed class AgentRemovePage(ReadHost read, RemoveAgent remove) : Page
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
        var result = await c.Run(remove, IdOf(c));
        return result.Ok ? PageResult.Redirect($"/hosts/{IdOf(c)}", "host.agent_removed") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("host.agent_remove_title").AddDialog(new ConfirmDialog("host.agent_remove_title",
            [new Muted(new El(Tag.Strong, new Text(_host.Name))), new Muted("host.agent_remove_text")],
            "host.agent_remove_go", $"/hosts/{_host.Id}/agent/remove", $"/hosts/{_host.Id}", problem: Form.Problem));
}

/// <summary>
/// Where the dialogs of one machine (rename, pair, delete) return to: they open from the list (<c>/hosts</c>) and from the machine's own page, which links them with <c>?from=host</c>. The value is a fixed word, never an address, so nothing a request says can name a place to go to.
/// </summary>
internal static class HostFrom
{
    private const string Word = "host";

    public static bool Is(PageContext c) => c.Query("from") == Word;

    public static string Query(bool fromHost) => fromHost ? "?from=" + Word : "";

    public static string Back(Guid id, bool fromHost) => fromHost ? $"/hosts/{id}" : "/hosts";
}
