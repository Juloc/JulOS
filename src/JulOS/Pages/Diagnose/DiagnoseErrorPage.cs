using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using JulOS.Errors;
using JulOS.Hub;

namespace JulOS.Diagnose;

/// <summary>
/// One group of errors of an app (the detail the diagnose page opens): what failed, where, how often, since when, in which versions, and the frames of the stack as the app sent them (text only, SEC-05). The owner of the
/// centre alone. Two buttons clear the reports (<see cref="ClearAppErrors"/>): this group, or all groups of this app; both are posts of the page and work without script. A group that is gone is a 404.
/// </summary>
[Page("/settings/diagnose/errors/{app}/{fp}", HubPermissions.Centre, MaxBody = 4096)]
public sealed class DiagnoseErrorPage(ReadErrorGroup read, ClearAppErrors clear) : Page
{
    private DiagErrorDetail _view = null!;

    private static Guid AppOf(PageContext c) => Guid.TryParse(c.Route("app"), out var id) ? id : Guid.Empty;

    private static string FingerprintOf(PageContext c) => c.Route("fp") ?? "";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, new ErrorGroupAsk(AppOf(c), FingerprintOf(c)));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var one = form.Get(FormState.FormField) == "diag-clear-group";
        if (!one && form.Get(FormState.FormField) != "diag-clear-app") return PageResult.Redirect(DiagnosePage.Address);
        var done = await c.Run(clear, new AppErrorsClear(AppOf(c), one ? FingerprintOf(c) : null));
        return done.Ok ? PageResult.Redirect(DiagnosePage.Address, "diagnose.cleared") : PageResult.Again(done.Error!);
    }

    private static string N(long n) => n.ToString(CultureInfo.InvariantCulture);

    public override void Define(PageBody page)
    {
        var g = _view.Group;
        var state = DiagnoseRules.StateOf(g.LastSeen, g.Count, _view.Now);
        var (key, kind) = state switch { ErrorState.New => ("diagnose.errors.new", "danger"), ErrorState.Rare => ("diagnose.errors.rare", "warn"), _ => ("diagnose.errors.fixed", "ok") };
        page.TitleOf(_view.AppName + " · " + DiagnosePage.TitleOf(g)).Back(DiagnosePage.Address);
        page.Add(new ProblemNotice(Form.Problem));
        var facts = new List<(string, IComponent)>
        {
            ("diagnose.err.state", new Badge(key, kind)),
            ("diagnose.err.kind", new T("diagnose.err.kind." + (g.Kind == "status" ? "status" : "exception"))),
            ("diagnose.err.count", new Text(N(g.Count))),
            ("diagnose.err.first", new When(g.FirstSeen)),
            ("diagnose.err.last", new When(g.LastSeen)),
            ("diagnose.err.versions", new Say("diagnose.ver.running", ("version", g.AppVersion), ("base", g.BaseVersion))),
        };
        if (g.Path is not null) facts.Add(("diagnose.err.path", new Text(g.Path)));
        if (g.Status is { } st) facts.Add(("diagnose.err.status", new Text(N(st))));
        if (g.Source is not null) facts.Add(("diagnose.err.source", new Text(g.Source)));
        page.Add(new Card("diagnose.err.what", new Facts([.. facts])));
        if (g.Frames.Count > 0) page.Add(new Card("diagnose.err.frames", new El(Tag.Pre, new Text(string.Join('\n', g.Frames))).Class("cat-code")));
        var address = "/settings/diagnose/errors/" + _view.AppId.ToString("D") + "/" + g.Fingerprint;
        page.Add(new El(Tag.Div,
            new PostButton(address, "diagnose.err.clear_group") { Kind = ButtonKind.Tonal, Mini = false, IconName = Ic.Trash, Fields = [(FormState.FormField, "diag-clear-group")] },
            new PostButton(address, "diagnose.err.clear_app") { Kind = ButtonKind.QuietDanger, Mini = false, IconName = Ic.Trash, Fields = [(FormState.FormField, "diag-clear-app")] }).Class("cluster"));
    }
}
