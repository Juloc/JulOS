using System.Globalization;
using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Google;

/// <summary>
/// The Google client of JulOS (area "Google" of the settings, decision 144; the owner of the centre alone, anybody else gets a 403): the ONE OAuth web client the owner sets up at Google once and every linked app with the hub right <c>google</c> may fetch. Paste Google's client file
/// or type the id and the secret; the secret is write-only (the field is empty, the page says only that one is stored, and nothing writes it back, not even after a wrong post). First the ONE return address to enter at Google (JulOS's public address and
/// <c>/outside/google/callback</c>, to copy) with whether the stored client lists it (decision 145); last the apps that use the client. Saving and removing are dangerous steps (AUTH-15): the press confirms. It works without script.
/// </summary>
[Page(GooglePage.Address, HubPermissions.Centre, MaxBody = 16384)]
public sealed class GooglePage(ReadGoogleClient read, SaveGoogleClient save, RemoveGoogleClient remove) : Page
{
    public const string Address = "/settings/google";

    private GoogleView _view = new(null, false, 0, null, [], null, false, []);

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (form.Get("do") == "remove")
        {
            var gone = await c.Run(remove, default);
            return gone.Ok ? PageResult.Redirect(Address, "google.removed") : PageResult.Again(gone.Error!);
        }
        var saved = await c.Run(save, new GoogleSaveInput(form.Get(GoogleRules.Json), form.Get(GoogleRules.Id), form.Get(GoogleRules.Secret), form.Get(GoogleRules.Uris)));
        return saved.Ok ? PageResult.Redirect(Address, "google.saved") : PageResult.Again(saved.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("google.title").Sub("google.intro").Back("/settings").Layout("narrow stack");
        page.Add(new ProblemNotice(Form.Problem));
        var v = _view;

        // the ONE address that goes into Google
        page.Add(new Card("google.address",
            new Muted("google.address_text"),
            v.Address is null
                ? new Notice("warn", new T("google.address_none"))
                : new El(Tag.Div, v.SecretSet ? [new CopyText(v.Address), v.Listed ? Badge.Ok("google.listed") : Badge.Gone("google.not_listed")] : [new CopyText(v.Address)]).Class("cluster")));

        // what is stored
        if (v.SecretSet)
            page.Add(new Card("google.stored",
                new Facts(
                    ("google.client_id", new Text(v.ClientId ?? "")),
                    ("google.secret", Badge.Ok("google.secret_kept")),
                    ("google.version", new Text(v.Version.ToString(CultureInfo.InvariantCulture))),
                    ("google.updated", v.UpdatedAt is { } at ? new SayAt("google.updated_at", "date", at) : new Text("-"))),
                new El(Tag.Div, new PostButton(Address, "google.remove") { Kind = ButtonKind.Outline, IconName = Ic.Trash, Confirms = RemoveGoogleClient.Purpose, Fields = [("do", "remove")] }).Class("cluster")));
        else
            page.Add(new Notice("info", new T("google.none")));

        // the form: the file, or the id and the secret
        const string id = "google-form";
        page.Add(new Card("google.set",
            new Muted("google.set_text"),
            new Form(Address,
                new FormControl(GoogleRules.Json, "google.json", Form, ControlKind.Multiline, GoogleRules.MaxJson).Hint("google.json_hint").Hints("off").Raw().NoEcho(),
                new FormControl(GoogleRules.Id, "google.client_id", Form, maxLength: GoogleRules.MaxClientId, start: v.ClientId ?? "").Hints("off").Raw(),
                new FormControl(GoogleRules.Secret, "google.secret", Form, ControlKind.Password, GoogleRules.MaxSecret).Hint(v.SecretSet ? "google.secret_keep_hint" : "google.secret_hint").Hints("off").NoEcho(),
                new FormControl(GoogleRules.Uris, "google.uris", Form, ControlKind.Multiline, 3000, string.Join('\n', v.RedirectUris)).Hint("google.uris_hint").Hints("off").Raw(),
                new El(Tag.Div, new Button("common.save", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }).Class("cluster")) { Id = id, Confirms = SaveGoogleClient.Purpose }));

        // ending the whole access of the person (decision 146)
        page.Add(new Card("google.end",
            new Muted("google.end_text"),
            new El(Tag.Div, new LinkButton(GoogleEndPage.Address, "google.end_check", ButtonKind.Outline)).Class("cluster")));

        // the apps that use it
        page.Add(new Card("google.apps",
            new Muted("google.apps_text"),
            v.Apps.Count == 0
                ? new Muted("google.apps_none")
                : new RowList(v.Apps.Select(a => (IComponent)new ListRow(new Lead(Ic.Grid), new Text(a.Name), new Muted(new Text(a.Origin)))))));
    }
}
