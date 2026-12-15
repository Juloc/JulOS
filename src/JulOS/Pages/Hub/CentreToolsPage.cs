using Base.Service;
using Base.Ui;
using JulOS.Tools;

namespace JulOS.Hub;

/// <summary>
/// The setup of the AI app's tools in the centre (step 4, decisions 22 to 27): which connected app is THE AI app (its address) and, in a list, the apps the AI app reaches (the address statements for an app are made for, and the id the app has itself, come from its live link with
/// the right <c>tools</c>, decision 32; an app without one shows that it is not linked and links to its own page of the centre, decision 106). A dangerous step (AUTH-15, decision 762: "Really?" on the same page, the press runs it). The owner of the centre alone; a visit of
/// anybody else is a 403 (the read refuses first).
/// </summary>
[Page("/centre/tools", HubPermissions.Centre, MaxBody = 8192)]
public sealed class CentreToolsPage(ReadToolSetup read, SetToolAiOrigin setAi) : Page
{
    private ToolSetup _setup = new(null, []);

    private static readonly Column<ToolSetupApp>[] Columns =
    [
        new("tools.col.app", static (ref Html h, ToolSetupApp a) => h.Text(a.Name)) { Link = static (ref Html h, ToolSetupApp a) => h.SetUrl(Attr.Href, "/centre/apps/", a.AppId), Wrap = true },
        new("tools.col.origin", static (ref Html h, ToolSetupApp a) => { if (a.Origin is { } o) h.Text(o); else Badge.Write(ref h, "tools.not_linked", ""); }) { From = ColumnFrom.M },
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
