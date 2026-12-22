using Base.Service;
using Base.Ui;

namespace JulOS.Google;

/// <summary>
/// "Google ganz trennen" (<c>/settings/google/disconnect</c>, decision 146): the visit first asks every linked app with the right google whether it holds a connection for the person and names each: it loses Google, it has none, or
/// it was not reached. It is every signed-in person's own page (each connects their own Google account, and an app sends them here), in the personal part of the settings; it is only ever about the caller. One button (the one confirmation) sends the order to all of them, and the answer to that press shows the result per app. It works without script.
/// </summary>
[Page(GoogleEndPage.Address, Permissions.Session, MaxBody = 4096)]
// the visit asks every linked app, side by side, each with 5 seconds: the service's own statements and calls are its cost, not a page that loops
[Budget(Trips = 8, Ms = 6000)]
public sealed class GoogleEndPage(AskGoogleGrant ask, EndGoogleGrant end) : Page
{
    public const string Address = "/settings/google/disconnect";

    private GoogleRound _apps = new([]);
    private GoogleRound? _done;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(ask, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _apps = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(end, default);
        if (!result.Ok) return PageResult.Again(result.Error!);
        _done = result.Value;
        return PageResult.Render();
    }

    private static RowList Rows(GoogleRound round, Func<bool?, Badge> say) =>
        new(round.Apps.Select(a => (IComponent)new ListRow(new Lead(Ic.Grid), new Text(a.Name), new Muted(new Text(a.Origin)), say(a.Yes)))
            .Concat(round.Unnamed ? [new ListRow(new Lead(Ic.Grid), new T("google.unnamed"), new Muted("google.unnamed_text"), say(null))] : []));

    public override void Define(PageBody page)
    {
        page.Title("google.end").Sub("google.end_text").Back("/settings").Layout("narrow stack");
        page.Add(new ProblemNotice(Form.Problem));
        if (_done is { } done)
        {
            page.Add(new Card("google.result", GooglePage.Spaced(done.Apps.Count == 0 && !done.Unnamed ? new Muted("google.end_no_apps") : Rows(done, yes => yes switch { true => Badge.Ok("google.revoked"), false => Badge.Neutral("google.revoke_nothing"), _ => Badge.Gone("google.unreached") }),
                new Muted("google.result_text"))));
            return;
        }
        if (_apps.Apps.Count == 0 && !_apps.Unnamed)
        {
            page.Add(new Card("google.check", GooglePage.Spaced(new Muted("google.end_no_apps"))));
            return;
        }
        var something = _apps.Unnamed || _apps.Apps.Any(a => a.Yes != false);
        page.Add(new Card("google.check", GooglePage.Spaced(Rows(_apps, yes => yes switch { true => Badge.Danger("google.loses"), false => Badge.Neutral("google.not_connected"), _ => Badge.Gone("google.unreached") }),
            new Muted(something ? "google.check_text" : "google.end_nothing"),
            something ? new El(Tag.Div, new PostButton(Address, "google.end_now") { Kind = ButtonKind.Primary, IconName = Ic.Trash, Confirms = EndGoogleGrant.Purpose }).Class("cluster") : new El(Tag.Div))));
    }
}
