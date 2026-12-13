using Base.Core;
using Base.Service;
using Base.Ui;

namespace JulOS.Hub;

/// <summary>
/// The address of the centre (the setting <c>oidc.issuer</c>, decision 16): shown with what changing it means, since every connected app knows the centre by it and breaks until each one is changed too. An empty field puts back "not set" and the centre answers 503 until it is set
/// again. A dangerous step (AUTH-15). The owner of the centre alone.
/// </summary>
[Page("/centre/address", HubPermissions.Centre, MaxBody = 4096)]
public sealed class CentreAddressPage(ReadCentre read, SaveCentreAddress save) : Page
{
    private string? _issuer;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _issuer = result.Value.Issuer;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(save, new AddressInput(form.Get("issuer")));
        return result.Ok ? PageResult.Redirect("/centre", "centre.saved") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "address-form";
        page.Title("centre.address_title").AddDialog(new DialogCard("centre.address_title", "/centre",
            [
                new ProblemNotice(Form.Problem),
                new Notice("warn", new T("centre.address_warn")),
                new Form("/centre/address", new FormControl("issuer", "centre.address", Form, maxLength: 200, start: _issuer ?? "").Hint("centre.address_hint").Hints("off").Raw()) { Id = id },
            ],
            [], [new LinkButton("/centre", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("common.save") { FormId = id, IconName = Ic.Check }]));
    }
}

/// <summary>
/// Hands the centre to another administrator: the one who is <c>admin</c> in every app. Only an active administrator of JulOS can be chosen. The sessions of both people in the apps end, since their roles change everywhere (decision 18). A dangerous step (AUTH-15).
/// The owner of the centre alone (the read of the choices refuses anybody else).
/// </summary>
[Page("/centre/owner", HubPermissions.Centre, MaxBody = 4096)]
public sealed class CentreOwnerPage(ReadOwnerChoices read, SetCentreOwner set) : Page
{
    private List<AppPerson> _others = [];

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _others = [.. result.Value.Where(p => !p.Owner)];
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!Guid.TryParse(form.Get("person"), out var person)) return PageResult.Again(CentreErrors.Field("person", "hub.owner_target"));
        var result = await c.Run(set, person);
        return result.Ok ? PageResult.Redirect("/centre", "centre.owner_saved") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        const string id = "owner-form";
        if (_others.Count == 0)
        {
            page.Title("centre.owner_title").AddDialog(new DialogCard("centre.owner_title", "/centre", [new Notice("info", new T("centre.owner_nobody"))], [], [new LinkButton("/centre", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }], size: 's'));
            return;
        }
        var choices = _others.Select(p => new Choice(p.Id.ToString(), "", Text: p.Name)).ToArray();
        page.Title("centre.owner_title").AddDialog(new DialogCard("centre.owner_title", "/centre",
            [
                new ProblemNotice(Form.Problem),
                new Muted("centre.owner_text"),
                new Form("/centre/owner", new FormSelect("person", "centre.owner", Form, choices)) { Id = id },
            ],
            [], [new LinkButton("/centre", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }, new Button("centre.hand_over_go") { FormId = id, IconName = Ic.User }], size: 's'));
    }
}

/// <summary>The question before the signing key is rotated: the new key signs from now on, the old one only stays in the key list of the centre while tokens it signed can still be alive, so no app is cut off. A dangerous step (AUTH-15). The owner of the centre alone.</summary>
[Page("/centre/keys/rotate", HubPermissions.Centre, MaxBody = 4096)]
public sealed class CentreRotatePage(ReadCentre read, RotateSigningKey rotate) : Page
{
    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);          // the owner alone: a visit of anybody else is a 403 here
        if (!result.Ok) c.Fail(result.Error!);
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(rotate, default);
        return result.Ok ? PageResult.Redirect("/centre", "centre.rotated") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page) =>
        page.Title("centre.rotate_title").AddDialog(new ConfirmDialog("centre.rotate_title", [new Muted("centre.rotate_text")],
            "centre.rotate", "/centre/keys/rotate", "/centre", danger: false, icon: Ic.Refresh, problem: Form.Problem));
}
