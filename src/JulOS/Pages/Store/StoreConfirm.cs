using Base.Ui;
using JulOS.Links;

namespace JulOS.Store;

/// <summary>
/// The confirm card of the store, shared by the page of an install and the page of a connect (C-14): the address, how the app is reached, the rights it will get and the one button. What the app gets stands on this page BEFORE the owner presses (decision 117): each right in plain words
/// (the texts of the consent page, <c>connect.scope.*</c>) and a strong one marked with a warn badge (<see cref="StoreRules.IsStrong"/>).
/// </summary>
internal static class StoreConfirm
{
    /// <summary>The rights, one row each: the plain text of the right, and for a strong one a warn badge. The same list the install code is made from (<see cref="StoreRules.RightsFor"/>).</summary>
    public static IComponent Rights(IReadOnlyList<string> rights, string titleKey = "store.rights", string hintKey = "store.rights_hint", string? id = null) => new Card(titleKey,
        new Muted(new T(hintKey)),
        new RowList(rights.Select(r => (IComponent)new ListRow(new Lead(StoreRules.IsStrong(r) ? Ic.Alert : Ic.Check, StoreRules.IsStrong(r) ? "d" : null), new T(TextOf(r)), null,
            StoreRules.IsStrong(r) ? [new Badge("store.rights.strong", "warn")] : [])))) { Id = id };

    /// <summary>The text of a right: the one of the consent page for a right JulOS offers, else the plain name (never a raw word of an outside server: only rights from <see cref="StoreRules.RightsFor"/> get here).</summary>
    private static string TextOf(string right) => LinkRules.Scopes.FirstOrDefault(s => s.Key == right)?.TextKey ?? "store.rights.other";

    /// <summary>The card of a foreign app with no web page: no address, reach or protection field, the post says so (<c>nopage=1</c>) and one Install button.</summary>
    public static Card NoPageCard(ProposalView v, FormState form)
    {
        const string id = "install-form";
        return new Card("store.confirm",
            new ProblemNotice(form.Problem),
            new Form($"/store/{v.App}/install", new HiddenField("nopage", "1")) { Id = id },
            new El(Tag.Div, new Button("store.install") { FormId = id, IconName = Ic.Plus }, new LinkButton("/store", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }).Class("cluster")) { Id = "install" };
    }

    /// <summary>The form and its button. <paramref name="moveLink"/>: the app is linked already; the address starts empty and another one moves the link there. <paramref name="connect"/>: the post goes to <c>/store/&lt;app&gt;/connect</c> and the button says Connect.</summary>
    public static Card Card(ProposalView v, FormState form, string? linked, bool connect, bool moveLink = false, string? anchor = null)
    {
        const string id = "install-form";
        var path = $"/store/{v.App}/{(connect ? "connect" : "install")}";
        return new Card("store.confirm",
            new ProblemNotice(form.Problem),
            linked is null ? new Text("") : new Notice("warn", new Say("store.link_exists", ("name", linked))),
            new Form(path,
                new FormControl("host", "store.host", form, maxLength: 253, start: moveLink ? "" : v.Host).Hint(moveLink ? "store.host_hint_move" : connect ? "store.host_hint_connect" : v.Problem is null ? "store.host_hint" : "store.host_hint_own").Hints("off").Raw().Required(),
                new FormSegmented("reach", "store.reach", form, [new Choice(StoreRules.Home, "store.reach.home"), new Choice(StoreRules.Internet, "store.reach.internet")], v.Reach),
                new FormCheck("protected", "store.protected", form, start: v.Protected),
                new Muted(new T("store.protected_hint")),
                linked is null ? new Text("") : new FormCheck("replace_link", "store.replace_link", form)) { Id = id },
            new El(Tag.Div, new Button(connect ? "store.connect_app" : "store.install") { FormId = id, IconName = connect ? Ic.Link : Ic.Plus }, new LinkButton("/store", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }).Class("cluster")) { Id = anchor };
    }
}
