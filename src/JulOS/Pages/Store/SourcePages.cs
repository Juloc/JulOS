using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Store;

// The two dialogs of the sources (decision 156), opened over the administration; without script each is a page of its own (PAGE-01).

/// <summary>"Add a source": the address and the name, the rest under "More". The token is never written back into the page. The owner of the centre alone.</summary>
[Page("/store/admin/sources/new", HubPermissions.Centre, MaxBody = 4096)]
public sealed class SourceNewPage(ReadStoreSources read, AddStoreSource add) : Page
{
    private bool _keyInAddress;          // an address that was posted with a name or key in it is not written back

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        if (result.Value.Sources is null) c.Fail(StoreErrors.From(new DockerAppException(result.Value.Problem ?? "no_sources_door")));
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        _keyInAddress = form.Get("url").Contains('@');
        // only the dialog's own button posts on: a post without its press would be answered with "Really?", which writes every field back into the page, the token too
        if (form.Get(StepUpRule.ButtonField) != AddStoreSource.Purpose) return PageResult.Again(StepUpRule.Needed(AddStoreSource.Purpose));
        var result = await c.Run(add, new SourceInput(form.Get("name"), form.Get("url"), form.Get("branch"), form.Get("folder"), form.Get("token")));
        return result.Ok ? PageResult.Redirect("/store/admin", result.Value.Failed ? "store.source_added_unread" : "store.source_added") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "source-form", path = "/store/admin/sources/new";
        var more = new FoldCard("store.source_more",
            new FormControl("branch", "store.source_branch", Form, maxLength: StoreRules.MaxBranch).Hint("store.source_branch_hint").Hints("off").Raw(),
            new FormControl("folder", "store.source_folder", Form, maxLength: StoreRules.MaxFolder).Hint("store.source_folder_hint").Hints("off").Raw(),
            new FormControl("token", "store.source_token", Form, ControlKind.Password, StoreRules.MaxToken).Hint("store.source_token_hint").Hints("new-password").Raw().NoEcho())
        {
            Quiet = true, Open = Form.Error("branch") is not null || Form.Error("folder") is not null || Form.Error("token") is not null,
        };
        var url = new FormControl("url", "store.source_url", Form, maxLength: StoreRules.MaxSourceAddress).Hint("store.source_url_hint").Hints("off", "url").Raw().Required().Autofocus();
        if (_keyInAddress) url.NoEcho();
        page.Title("store.source_add").AddDialog(new DialogCard("store.source_add", "/store/admin",
            [new ProblemNotice(Form.Problem),
                new Form(path,
                    new Muted(new T("store.source_trust")),
                    url,
                    new FormControl("name", "store.source_name", Form, maxLength: StoreRules.MaxSourceName).Hints("off").Required(),
                    more) { Id = id, Layout = "stack", Confirms = AddStoreSource.Purpose }],
            [], [new LinkButton("/store/admin", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("store.source_add_go") { FormId = id, IconName = Ic.Plus }]));
    }
}

/// <summary>The question before a source is removed. When apps were installed from it the docker app asks once more, and the dialog says that they stay. The owner of the centre alone.</summary>
[Page("/store/admin/sources/{id:guid}/remove", HubPermissions.Centre, MaxBody = 4096)]
public sealed class SourceRemovePage(ReadStoreSources read, RemoveStoreSource remove) : Page
{
    private StoreSource _source = null!;
    private bool _appsStay;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        if (result.Value.Sources is not { } sources) { c.Fail(StoreErrors.From(new DockerAppException(result.Value.Problem ?? "no_sources_door"))); return; }
        if (sources.FirstOrDefault(s => s.Id == c.RouteGuid("id")) is not { } source) { c.Fail(SourceGate.Gone); return; }
        _source = source;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        // a post comes before Load: the source is the one of the address
        var result = await c.Run(remove, new SourceRemoveInput(c.RouteGuid("id") ?? Guid.Empty, form.Get("confirm") == "1"));
        if (result.Ok) return PageResult.Redirect("/store/admin", "store.source_removed");
        if (result.Error!.Code != "store.confirm_needed") return PageResult.Again(result.Error);
        await Load(c);          // a page shown after a post is not loaded by itself
        _appsStay = true;          // the same question once more, now saying that the apps stay
        return PageResult.Render();
    }

    public override void Define(PageBody page) =>
        page.Title("store.sources").AddDialog(new ConfirmDialog("store.source_remove_title",
            [new Muted(_appsStay ? "store.source_remove_apps" : "store.source_remove_text")],
            _appsStay ? "store.source_remove_anyway" : "store.remove", $"/store/admin/sources/{_source.Id:D}/remove", "/store/admin", problem: Form.Problem)
        {
            Confirms = RemoveStoreSource.Purpose, TitleValues = [("name", _source.Name)], Fields = _appsStay ? [new HiddenField("confirm", "1")] : null,
        });
}
