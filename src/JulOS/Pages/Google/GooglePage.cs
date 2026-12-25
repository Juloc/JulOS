using System.Text;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using JulOS.Hub;
using JulOS.Store;

namespace JulOS.Google;

/// <summary>
/// Google in JulOS (area "Google" of the settings, decision 144; the owner of the centre alone, anybody else gets a 403), one page for the one question "is Google set up, which of my apps use it, what is next". With no client yet: five numbered cards (project,
/// interfaces, consent screen, client with JulOS's ONE address, the file drop) and typing by hand folded away. With a client: one calm line, at once the apps ("Uses Google" or the one key "Grant", "Grant all" for several; the tap gives only the right
/// <c>google</c>, <see cref="GrantRights"/> with <see cref="GrantInput.Only"/>, each app on its own), and changing or removing the client folded away at the end. The secret is write-only. Saving and removing are dangerous steps (AUTH-15): the press or the
/// chosen file confirms. It works without script.
/// </summary>
[Page(GooglePage.Address, HubPermissions.Centre, MaxBody = 64 * 1024)]
// "Grant all" is one post that runs the grant once for each app, each in its own transaction, and reads the list again after it
[Budget(Calls = 16, Trips = 64, Ms = 6000)]
public sealed class GooglePage(ReadGoogleClient read, SaveGoogleClient save, GrantRights grant, AppInfo app, TextCatalog texts, ILogger<GooglePage> log) : Page
{
    public const string Address = "/settings/google";

    /// <summary>The name of the file field of the drop.</summary>
    public const string File = "file";

    // the guide is written for Google's console; which app needs which interface stands in GoogleInterfaces
    private const string Console = "https://console.cloud.google.com/";

    private GoogleView _view = new(null, false, 0, null, [], null, false, []);
    private string _language = "en";
    private readonly Dictionary<string, Error> _failed = new(StringComparer.Ordinal);

    public override async ValueTask Load(PageContext c)
    {
        _language = StoreWords.LanguageOf(texts, c);
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        // a post is not loaded before (the page is read again only when it is shown again), so what the taps need is read here; the service refuses anybody but the owner
        _language = StoreWords.LanguageOf(texts, c);
        var now = await c.Run(read, default);
        if (!now.Ok) return PageResult.Fail(now.Error!);
        _view = now.Value;
        switch (form.Get("do"))
        {
            case "grant":
                return await GrantAsync(c, _view.Apps.Where(a => a.Id == form.Get("app") && a.Id is not null).ToList(), form.Get("app"));
            case "grant_all":
                return await GrantAsync(c, _view.Apps.Where(a => a.Use == GoogleUse.Missing).ToList(), null);
        }
        if (c.Request.HasFormContentType && c.Request.Form.Files.Count > 0) return await DropAsync(c);
        return await SaveAsync(c, new GoogleSaveInput("", form.Get(GoogleRules.Id), form.Get(GoogleRules.Secret), form.Get(GoogleRules.Uris)));
    }

    /// <summary>The dropped file: read only as far as a client file can be long; a file that is not one says why, and nothing of it is ever written back.</summary>
    private async ValueTask<PageResult> DropAsync(PageContext c)
    {
        var files = c.Request.Form.Files;
        if (files.Count != 1 || files[0].Length == 0) return Refused("empty");
        if (files[0].Length > GoogleRules.MaxJson) return Refused("big");
        string text;
        try
        {
            await using var stream = files[0].OpenReadStream();
            using var buffer = new MemoryStream();
            await stream.CopyToAsync(buffer, c.Ct);
            text = new UTF8Encoding(false, throwOnInvalidBytes: true).GetString(buffer.ToArray()).TrimStart('\uFEFF');
        }
        catch (DecoderFallbackException) { return Refused("json"); }
        return GoogleRules.FileWhy(text) is { } why ? Refused(why) : await SaveAsync(c, new GoogleSaveInput(text, "", "", ""));
    }

    private static PageResult Refused(string why) => PageResult.Again(new Error(ErrorKind.Invalid, "google.file_" + why, "This is not the client file of a Google web client."));

    private async ValueTask<PageResult> SaveAsync(PageContext c, GoogleSaveInput input)
    {
        var saved = await c.Run(save, input);
        if (!saved.Ok) return PageResult.Again(saved.Error!);
        return PageResult.Redirect(Address, _view.Apps.Any(a => a.Use == GoogleUse.Missing) ? "google.saved_grant" : "google.saved");
    }

    /// <summary>The right <c>google</c> and only that one, for each of these apps in a transaction of its own: a failure of one is said at that app and the others go on.</summary>
    private async ValueTask<PageResult> GrantAsync(PageContext c, IReadOnlyList<GoogleApp> apps, string? asked)
    {
        if (apps.Count == 0 && asked is not null) apps = [new GoogleApp(asked, asked, null, null, false, GoogleUse.Missing)];          // a post for an app the list does not know: the service says what is wrong with it
        foreach (var a in apps)
        {
            Result<Granted> done;
            try { done = await c.Run(grant, new GrantInput(a.Id!, Links.LinkRules.Google)); }
            catch (Exception e) when (e is not OperationCanceledException)          // its own transaction is undone; the other apps go on
            {
                log.LogError(e, "Google could not be given to {App}", a.Id);
                done = new Error(ErrorKind.Conflict, "google.grant_failed", "Google could not be given to this app.");
            }
            if (done.Ok) continue;
            if (done.Error!.Kind == ErrorKind.Forbidden) return PageResult.Fail(done.Error);
            _failed[a.Id!] = done.Error;
        }
        if (_failed.Count == 0) return PageResult.Redirect(Address, "google.granted");
        return PageResult.Again(_failed.Values.First());
    }

    public override void Define(PageBody page)
    {
        var v = _view;
        page.Title(v.SecretSet ? "google.title" : "google.setup_title").Back("/settings").Layout("narrow stack");
        if (!_failed.Keys.Any(id => v.Apps.Any(a => a.Id == id && a.Use != GoogleUse.Unreachable))) page.Add(new ProblemNotice(Form.Problem));          // said at the app when it has a row
        if (!v.SecretSet) { Setup(page, v); return; }
        Ready(page, v);
    }

    // ---- no client yet: the five steps ----

    private void Setup(PageBody page, GoogleView v)
    {
        page.Add(new Muted(new T("google.intro")));
        page.Add(Step("og-1", "google.s1.title", P("google.s1.text"), Cluster(Out(Console + "projectcreate", "google.s1.go")), new CopyText(app.Name)));
        page.Add(Step("og-2", "google.s2.title", Interfaces(v)));
        page.Add(Step("og-3", "google.s3.title", P("google.s3.text"), Cluster(Out(Console + "auth/branding", "google.s3.go1"), Out(Console + "auth/audience", "google.s3.go2")), new Muted("google.s3.why")));
        page.Add(Step("og-4", "google.s4.title", P("google.s4.text"), Cluster(Out(Console + "auth/clients/create", "google.s4.go")), P("google.s4.address"), TheAddress(v), P("google.s4.after")));
        page.Add(Step("og-5", "google.s5.title", P("google.s5.text"), Drop()));
        page.Add(new FoldCard("google.by_hand", ByHand(v)) { Open = Form.Problem is not null && Form.Problem.Fields is not null });
    }

    /// <summary>Step 2: the interfaces of the apps that are installed here, and one quiet line for the others.</summary>
    private static IComponent[] Interfaces(GoogleView v)
    {
        var here = (v.Installed ?? []).Concat(v.Apps.Select(a => a.Id)).Select(GoogleInterfaces.For).OfType<GoogleInterface>().ToHashSet();
        var needed = GoogleInterfaces.All.Where(here.Contains).ToList();
        var others = GoogleInterfaces.All.Where(i => !here.Contains(i)).ToList();
        List<IComponent> parts = [P(needed.Count > 0 ? "google.s2.text" : "google.s2.text_none")];
        if (needed.Count > 0) parts.Add(Cluster([.. needed.Select(i => Out(i.Address, "google.s2." + i.Word))]));
        if (others.Count > 0)
            parts.Add(Cluster([new Muted(needed.Count > 0 ? "google.s2.others" : "google.s2.any"), .. others.Select(i => new LinkButton(i.Address, "google.s2." + i.Word, ButtonKind.Quiet) { NewTab = true, IconName = Ic.External, Mini = true })]));
        return [.. parts];
    }

    private static IComponent TheAddress(GoogleView v) => v.Address is null ? new Notice("warn", new T("google.address_none")) : new CopyText(v.Address);

    private static IComponent Drop() => new FileDrop(Address, File)
    {
        Accept = ".json,application/json", TitleKey = "google.drop.title", HintKey = "google.drop.hint", SubmitKey = "google.drop.send", SendOnChoose = true,
        Hidden = [(StepUpRule.ButtonField, SaveGoogleClient.Purpose)],          // choosing the file is the confirmation (decision 465)
    };

    private IComponent ByHand(GoogleView v)
    {
        const string id = "google-form";
        return Spaced(new Muted("google.by_hand_text"),
            new Form(Address,
                new FormControl(GoogleRules.Id, "google.client_id", Form, maxLength: GoogleRules.MaxClientId, start: v.ClientId ?? "").Hints("off").Raw(),
                new FormControl(GoogleRules.Secret, "google.secret", Form, ControlKind.Password, GoogleRules.MaxSecret).Hint(v.SecretSet ? "google.secret_keep_hint" : "google.secret_hint").Hints("off").NoEcho(),
                new FormControl(GoogleRules.Uris, "google.uris", Form, ControlKind.Multiline, 3000, string.Join('\n', v.RedirectUris)).Hint("google.uris_hint").Hints("off").Raw(),
                new El(Tag.Div, new Button("common.save", ButtonKind.Primary) { FormId = id, IconName = Ic.Check }).Class("cluster")) { Id = id, Confirms = SaveGoogleClient.Purpose });
    }

    // ---- with a client: the line, the apps, the folded change ----

    private void Ready(PageBody page, GoogleView v)
    {
        var missing = v.Apps.Where(a => a.Use == GoogleUse.Missing).ToList();
        var uses = v.Apps.Where(a => a.Use == GoogleUse.Uses).ToList();
        var done = missing.Count == 0 && uses.Count > 0;
        // Google does not know JulOS's address: one amber card with the one thing to do, and no green line
        var unlisted = v.Address is not null && !v.Listed;
        if (unlisted) page.Add(Notice.Warn(Spaced(new El(Tag.Strong, new T("google.address_missing")), P("google.address_missing_text"), new CopyText(v.Address!), Cluster(Out(Console + "auth/clients", "google.open_google")), P("google.other_client"), Drop())));
        else page.Add(Notice.Ok(new T(done ? "google.done" : missing.Count > 0 ? "google.ready_grant" : "google.ready")));          // one green line, and it says what is next
        if (v.Address is null) page.Add(new Notice("warn", new T("google.address_none")));

        var away = v.Apps.Where(a => a.Use == GoogleUse.Unreachable).ToList();

        // "Grant all" stands above the list; the rows have the card's whole width (a flush card), so each app stays one line on a phone
        if (missing.Count > 1) page.Add(Cluster(new PostButton(Address, "google.grant_all") { Kind = ButtonKind.Primary, IconName = Ic.Key, Fields = [("do", "grant_all")] }));
        var shown = missing.Concat(uses).OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase).ToList();
        if (shown.Count > 0) page.Add(new Card("google.apps", new RowList(shown.Select(a => Row(a, missing.Count == 1)))) { Flush = true });
        else if (!v.StoreAway && away.Count == 0) page.Add(new Card("google.apps", Spaced(new Muted("google.apps_none"), Cluster(new LinkButton("/store", "google.to_store", ButtonKind.Outline) { IconName = "grid" }))));
        if (away.Count > 0) page.Add(new Muted(new Markup((ref Html h) =>
        {
            h.T("google.unreachable");
            foreach (var a in away)
            {
                h.Text(" ");
                h.Open(Tag.A); h.Set(Attr.Href, "/store/" + a.Id + "/install"); h.Text(NameOf(a)); h.Close(Tag.A);
            }
        })));
        if (v.StoreAway) page.Add(new Muted("google.store_away"));

        var about = new Muted(new Markup((ref Html h) =>
        {
            new Say("google.ready_id", ("id", OutsideClientFile.Shorten(v.ClientId ?? ""))).Write(ref h);
            if (v.UpdatedAt is { } since) { h.Text(" "); new SayAt("google.ready_since", "date", since).Write(ref h); }
        }));
        var change = Spaced(about, unlisted ? new El(Tag.Div) : Spaced(P("google.other_client"), Drop()),          // the drop stands in the amber card then
            new FoldCard("google.by_hand", ByHand(v)) { Quiet = true, Open = Form.Problem?.Fields is not null },
            Cluster(new LinkButton(RemoveGooglePage.Address, "google.remove", ButtonKind.Danger) { IconName = Ic.Trash, Dialog = true }));          // it asks first
        page.Add(new FoldCard("google.change", change) { Open = Form.Problem is not null && _failed.Count == 0 });
    }

    private string NameOf(GoogleApp a) => StoreWords.Name(a.Labels, _language) ?? a.Name;

    /// <summary>
    /// One calm row per app, one line high at every width: picture, name, under it what it needs or uses at Google, at the right the one key. While an app lacks the right, the key to the interface's page stands quiet beside it on a computer and in the row's "⋯" on a phone (where the keys are
    /// round as in the store's installed list); once it has the right, the page is in the "⋯" on every width.
    /// </summary>
    private IComponent Row(GoogleApp a, bool only)
    {
        var failed = a.Id is { } id && _failed.TryGetValue(id, out var error) ? error : null;
        var needs = GoogleInterfaces.For(a.Id);
        var uses = a.Use == GoogleUse.Uses;
        var name = NameOf(a);
        // an empty end of the row keeps it one line: a row with an end does not break its keys below the text
        List<IComponent> end = [new RowEnd()];
        if (needs is not null && !uses) end.Add(new OnlyWide(new LinkButton(needs.Address, "google.switch_on", ButtonKind.Quiet) { NewTab = true, IconName = Ic.External, Mini = true }));
        if (!uses) end.Add(new PostButton(Address, "google.grant") { Kind = only ? ButtonKind.Primary : ButtonKind.Outline, IconName = Ic.Key, Mini = true, PhoneRound = true, Fields = [("do", "grant"), ("app", a.Id!)] });
        else if (a.OpenAt is { } at) end.Add(new LinkButton(at, "store.open", ButtonKind.Outline) { IconName = Ic.Window, NewTab = true, InDesk = true, Mini = true, PhoneRound = true });
        if (needs is not null)
        {
            // an app that has the right keeps the page at Google in its "⋯" on every width
            var menu = new Menu("shell.head_more", MenuItem.Link("google.switch_on", needs.Address, Ic.External) with { NewTab = true }) { RowName = name };
            end.Add(uses ? menu : new OnlyPhone(menu));
        }
        IComponent? sub = failed is not null ? new ProblemText(failed)
            : uses ? new Markup((ref Html h) =>
            {
                h.Open(Tag.Span); h.Class("line"u8);
                Icon.WriteSmall(ref h, Ic.CheckCircle);          // the plain check, no pill; base has no part that tints it green in a row
                // beside the check a phone has no room for "Nutzt": the check says it there, and the row stays two lines
                if (needs is null)
                {
                    new OnlyWide(new T("google.uses")).Write(ref h);
                    new OnlyPhone(new T("google.title")).Write(ref h);
                }
                else
                {
                    new OnlyWide(Named("google.using", needs)).Write(ref h);
                    new OnlyPhone(new T(needs.NameKey)).Write(ref h);
                }
                h.Close(Tag.Span);
            })
            : needs is null ? null : Named("google.needs", needs);
        return new ListRow(new AppLead(name) { Image = a.Id is null ? null : StoreLook.Picture(a.Id, a.HasIcon) }, new Text(name), sub, [.. end]) { Danger = failed is not null };
    }

    /// <summary>A sentence with the interface's name in words (<c>{name}</c>).</summary>
    private static IComponent Named(string key, GoogleInterface api) => new Markup((ref Html h) =>
    {
        var name = h.Texts.TryGet(api.NameKey, out var text) ? Encoding.UTF8.GetString(text) : api.Api;
        new Say(key, ("name", name)).Write(ref h);
    });

    /// <summary>What stands in a card, with the usual space between its parts.</summary>
    internal static El Spaced(params IComponent[] parts) => new El(Tag.Div, parts).Class("stack");

    private static IComponent P(string key) => new El(Tag.P, new T(key));

    private static IComponent Cluster(params IComponent[] parts) => new El(Tag.Div, parts).Class("cluster");

    private static IComponent Out(string href, string labelKey) => new LinkButton(href, labelKey, ButtonKind.Tonal) { NewTab = true, IconName = Ic.External };

    private static IComponent Step(string id, string titleKey, params IComponent[] body) => new Card(titleKey, Spaced(body)) { Id = id };
}

/// <summary>
/// The question before the Google client is removed (it cannot be undone: the file from Google is needed again), with the apps that use Google now. The owner of the centre alone; the button is the step's confirmation (AUTH-15, decision 465).
/// </summary>
[Page(RemoveGooglePage.Address, HubPermissions.Centre, MaxBody = 4096)]
[Budget(Calls = 4, Trips = 16, Ms = 3000)]
public sealed class RemoveGooglePage(ReadGoogleClient read, RemoveGoogleClient remove, TextCatalog texts) : Page
{
    public const string Address = "/settings/google/remove";

    private string? _apps;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        var language = StoreWords.LanguageOf(texts, c);
        var names = result.Value.Apps.Where(a => a.Use == GoogleUse.Uses).Select(a => StoreWords.Name(a.Labels, language) ?? a.Name).ToList();
        _apps = names.Count == 0 ? null : string.Join(", ", names);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var gone = await c.Run(remove, default);
        return gone.Ok ? PageResult.Redirect(GooglePage.Address, "google.removed") : PageResult.Again(gone.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("google.remove_title").AddDialog(new ConfirmDialog("google.remove_title",
            _apps is null ? [new Muted("google.remove_text")] : [new Muted("google.remove_text"), new Muted(new Say("google.remove_apps", ("apps", _apps)))],
            "google.remove", Address, GooglePage.Address, problem: Form.Problem) { Confirms = RemoveGoogleClient.Purpose });
}
