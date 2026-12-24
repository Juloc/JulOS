using Base.Ui;
using JulOS.Links;

namespace JulOS.Store;

/// <summary>
/// The confirm card of the store, shared by the page of an install and the page of a connect (C-14): the address, how the app is reached, the rights it will get and the one button. What the app gets stands on this page BEFORE the owner presses (decision 117): one sentence, and a line of its own for each strong right (<see cref="StoreRules.IsStrong"/>).
/// </summary>
internal static class StoreConfirm
{
    /// <summary>
    /// What the app gets, said as text: ONE plain sentence of the ordinary rights in short words, and each strong right (<see cref="StoreRules.IsStrong"/>) as a line of its own with what it allows (the words of the consent page). Only the wording: the rights are the list the install
    /// code is made from (<see cref="StoreRules.RightsFor"/>).
    /// </summary>
    public static IComponent Rights(IReadOnlyList<string> rights) => new RightsText(rights);

    /// <summary>The text of a strong right: the one of the consent page, else the plain name (never a raw word of an outside server: only rights from <see cref="StoreRules.RightsFor"/> get here).</summary>
    private static string TextOf(string right) => LinkRules.Scopes.FirstOrDefault(s => s.Key == right)?.TextKey ?? "store.rights.other";

    private sealed class RightsText(IReadOnlyList<string> rights) : IComponent
    {
        /// <summary>The order the sentence names them in.</summary>
        private static readonly string[] Plain = [LinkRules.SignIn, LinkRules.Notify, LinkRules.Tools, LinkRules.Ai, LinkRules.Report];

        public void Write(ref Html h)
        {
            var words = new List<string>();
            foreach (var r in Plain) if (rights.Contains(r)) words.Add(h.Plain("store.says." + r));
            if (rights.Any(r => !StoreRules.IsStrong(r) && !Plain.Contains(r))) words.Add(h.Plain("store.says.other"));
            List<IComponent> lines = [];
            if (words.Count > 0)
            {
                var line = words.Count == 1 ? words[0] : string.Join(", ", words.Take(words.Count - 1)) + " " + h.Plain("store.says.and") + " " + words[^1];
                lines.Add(new El(Tag.P, new Text(char.ToUpperInvariant(line[0]) + line[1..] + ".")));
            }
            lines.AddRange(rights.Where(StoreRules.IsStrong).Select(r => (IComponent)new Notice("warn", new T(TextOf(r)))));
            new El(Tag.Div, [.. lines]).Class("stack").Write(ref h);
        }
    }

    /// <summary>The named parts of the app's page a start changes.</summary>
    private static readonly string[] Changes = ["banner", "jobarea", "start"];

    /// <summary>The card of a foreign app with no web page: no address, reach or protection field, the post says so (<c>nopage=1</c>) and one Install button.</summary>
    public static Card NoPageCard(ProposalView v, FormState form)
    {
        const string id = "install-form";
        return new Card("store.confirm",
            new ProblemNotice(form.Problem),
            new Form($"/store/{v.App}/install", new HiddenField("nopage", "1")) { Id = id, SwapParts = Changes },
            new El(Tag.Div, new Button("store.install") { FormId = id, IconName = Ic.Plus }, new LinkButton("/store", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }).Class("cluster")) { Id = "install" };
    }

    /// <summary>
    /// The form and its button. An install asks ONE thing, in words: who reaches the app (decision 150), with the safe answer chosen; the address the docker app proposes stands as text and can be changed in a fold of its own. What the app gets stands right above the button. <paramref name="connect"/>: the post goes to <c>/store/&lt;app&gt;/connect</c>,
    /// the page shows the address, reach and protection as before and the button says Connect; <paramref name="moveLink"/>: the app is linked already, the address starts empty and another one moves the link there.
    /// </summary>
    public static Card Card(ProposalView v, FormState form, string? linked, bool connect, bool moveLink = false, string? anchor = null)
    {
        const string id = "install-form";
        var path = $"/store/{v.App}/{(connect ? "connect" : "install")}";
        var host = new FormControl("host", "store.host", form, maxLength: 253, start: moveLink ? "" : v.Host).Hint(moveLink ? "store.host_hint_move" : connect ? "store.host_hint_connect" : v.Problem is null ? "store.host_hint" : "store.host_hint_own").Hints("off").Raw().Required();
        List<IComponent> fields = [];
        if (!connect)
        {
            fields.Add(new ChoiceTiles("access", "store.access", form,
                [new Tile(StoreAccess.Protected, "store.access.protected", "store.access.admins_only"), new Tile(StoreAccess.Home, "store.access.home", "store.access.home_line"), new Tile(StoreAccess.Open, "store.access.open", "store.access.open_line")], v.DefaultAccess));
            // without a proposal the address has to be typed: it stands open then
            if (v.Host.Length == 0 || form.Problem is not null) fields.Add(host);
            else
            {
                fields.Add(new El(Tag.P, new Say("store.address_is", ("host", v.Host))));
                fields.Add(new FoldCard("store.address_change", host));
            }
        }
        else
        {
            fields.Add(host);
            fields.Add(new FormSegmented("reach", "store.reach", form, [new Choice(StoreRules.Home, "store.reach.home"), new Choice(StoreRules.Internet, "store.reach.internet")], v.Reach));
            fields.Add(new FormCheck("protected", "store.protected", form, start: v.Protected));
            fields.Add(new Muted(new T("store.protected_hint")));
        }
        if (linked is not null) fields.Add(new FormCheck("replace_link", "store.replace_link", form));
        if (!v.Foreign) fields.Add(Rights(v.Rights ?? []));          // last, right above the button; a foreign app gets no right of the family (the docker app registers its sign-in client itself, decision 129)
        return new Card("store.confirm",
            new ProblemNotice(form.Problem),
            linked is null ? new Text("") : new Notice("warn", new Say("store.link_exists", ("name", linked))),
            new El(Tag.Div, new Form(path, [.. fields]) { Id = id, SwapParts = connect ? null : Changes },
                new El(Tag.Div, new Button(connect ? "store.connect_app" : "store.install") { FormId = id, IconName = connect ? Ic.Link : Ic.Plus }, new LinkButton("/store", "common.cancel", ButtonKind.Quiet) { IconName = Ic.X }).Class("cluster")).Class("stack")) { Id = anchor };
    }
}
