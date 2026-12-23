using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>
/// The two settings of the store (decisions 37 to 40): which connected app is the docker app (its address) and, when installed apps reach JulOS under another address from inside their network, that one (<c>hubInner</c>). The docker app itself is connected on the base's page
/// <c>/settings/connect</c> with the right <c>install</c>; this only names it. A dangerous step (AUTH-15): its button is the confirmation (decision 91). The owner of the centre alone; a visit of anybody else is a 403.
/// </summary>
[Page("/store/settings", HubPermissions.Centre, MaxBody = 8192)]
public sealed class StoreSettingsPage(ReadStore readStore, ReadStoreSettings read, SetStoreSettings set, TimeProvider clock) : Page
{
    private StoreSettingsInput _view = new(null, null);
    private StoreView _store = new(null, null, "docker_off", null, false, false, [], []);

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        var store = await c.Run(readStore, default);
        if (store.Ok) _store = store.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(set, new StoreSettingsInput(form.Get("docker_origin"), form.Get("hub_inner")));
        return result.Ok ? PageResult.Redirect("/store", "store.saved") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "store-form";
        // a dialog over the store page (DialogCard.Over): the store stands dimmed behind it, closing is the link back
        StorePage.Build(page, _store, StorePage.Asked.Nothing, clock.GetUtcNow());
        page.Add(new DialogCard("store.settings_title", "/store",
            [
                new Muted("store.settings_text"),
                new ProblemNotice(Form.Problem),
                new Form("/store/settings",
                    new FormControl("docker_origin", "store.docker_origin", Form, maxLength: 200, start: _view.DockerOrigin ?? "").Hint("store.docker_origin_hint").Hints("off").Raw(),
                    new FormControl("hub_inner", "store.hub_inner", Form, maxLength: 200, start: _view.HubInner ?? "").Hint("store.hub_inner_hint").Hints("off").Raw()) { Id = id, Confirms = SetStoreSettings.Purpose },
            ],
            [], [new LinkButton("/store", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save") { FormId = id, IconName = Ic.Check }]) { Over = true });
    }
}
