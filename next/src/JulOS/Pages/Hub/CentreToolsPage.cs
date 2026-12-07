using Base.Service;
using Base.Ui;
using JulOS.Tools;

namespace JulOS.Hub;

/// <summary>
/// The setup of the AI app's tools in the centre (step 4, decisions 22 to 27): which connected app is THE AI app (its address) and, in a list, what is set for each registered app (the address statements for it are made for, and the id the app has itself); each app has a
/// page of its own to change it (a list of forms would grow with the number of apps). An app that is linked (step 4) says them itself and is shown here read only; the owner's hand is for apps that are not linked. A dangerous step (AUTH-15: the proof is asked and the post runs again after it). The owner of the centre alone; a visit of
/// anybody else is a 403 (the read refuses first).
/// </summary>
[Page("/centre/tools", HubPermissions.Centre, MaxBody = 8192)]
public sealed class CentreToolsPage(ReadToolSetup read, SetToolAiOrigin setAi) : Page
{
    private ToolSetup _setup = new(null, []);

    private static readonly Column<ToolSetupApp>[] Columns =
    [
        new("tools.col.app", static (ref Html h, ToolSetupApp a) => h.Text(a.Name)) { Link = static (ref Html h, ToolSetupApp a) => h.SetUrl(Attr.Href, "/centre/tools/apps/", a.AppId), Wrap = true },
        new("tools.col.origin", static (ref Html h, ToolSetupApp a) => { if (a.Origin is { } o) h.Text(o); else Badge.Write(ref h, "tools.out_of_reach", ""); }) { From = ColumnFrom.M },
        new("tools.col.id", static (ref Html h, ToolSetupApp a) => h.Text(a.ToolAppId ?? "")) { From = ColumnFrom.L, PhoneHide = true },
    ];

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _setup = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var ai = await c.Run(setAi, new AiOriginInput(form.Get("origin")));
        return ai.Ok ? PageResult.Redirect("/centre/tools", "tools.saved") : PageResult.Again(ai.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("tools.title").Sub("tools.intro").Action(new LinkButton("/centre", "approvals.back", ButtonKind.Outline) { IconName = Ic.Left });
        page.Add(new Card("tools.ai_title",
            new Muted("tools.ai_text"),
            new Form("/centre/tools", new ProblemNotice(Form.Problem),
                new FormControl("origin", "tools.ai_origin", Form, maxLength: 200, start: _setup.AiOrigin ?? "").Hint("tools.ai_origin_hint").Hints("off").Raw(),
                new Button("common.save") { IconName = Ic.Check }) { Id = "ai-form" }));
        page.Add(new Card("tools.apps_title", new Table<ToolSetupApp>(_setup.Apps, Columns, "tools.apps_empty") { LabelKey = "tools.apps_title" }) { Flush = true });
    }
}

/// <summary>One app of the centre: the address the statements for it are made for and the id the app has itself. Both empty takes the app out of reach of the AI app. The owner of the centre alone.</summary>
[Page("/centre/tools/apps/{id:guid}", HubPermissions.Centre, MaxBody = 8192)]
public sealed class CentreToolAppPage(ReadToolSetup read, SetToolApp set) : Page
{
    private ToolSetupApp? _app;

    private static Guid IdOf(PageContext c) => c.RouteGuid("id") ?? Guid.Empty;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _app = result.Value.Apps.FirstOrDefault(a => a.AppId == IdOf(c));
        if (_app is null) c.Fail(ToolErrors.AppMissing);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(set, new ToolAppInput(IdOf(c), form.Get("origin"), form.Get("tool_app")));
        return result.Ok ? PageResult.Redirect("/centre/tools", "tools.saved") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        var app = _app!;
        const string id = "tool-app-form";
        if (app.Linked)          // an app that is linked says its address and its id itself (decision 32)
        {
            page.Title("tools.app_title").AddDialog(new DialogCard("tools.app_title", "/centre/tools",
                [new Muted(new El(Tag.Strong, new Text(app.Name))), new Notice("", new T("tools.linked")),
                 new Facts(("tools.app_origin", new Text(app.Origin ?? "")), ("tools.app_id", new Text(app.ToolAppId ?? "")))],
                [], [new LinkButton("/centre/tools", "centre.done", ButtonKind.Primary) { IconName = Ic.Check }]));
            return;
        }
        page.Title("tools.app_title").AddDialog(new DialogCard("tools.app_title", "/centre/tools",
            [
                new ProblemNotice(Form.Problem),
                new Muted(new El(Tag.Strong, new Text(app.Name))),
                new Form($"/centre/tools/apps/{app.AppId}",
                    new FormControl("origin", "tools.app_origin", Form, maxLength: 200, start: app.Origin ?? app.SuggestedOrigin).Hint("tools.app_origin_hint").Hints("off").Raw(),
                    new FormControl("tool_app", "tools.app_id", Form, maxLength: 40, start: app.ToolAppId ?? "").Hint("tools.app_id_hint").Hints("off").Raw()) { Id = id },
            ],
            [], [new LinkButton("/centre/tools", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save") { FormId = id, IconName = Ic.Check }]));
    }
}
