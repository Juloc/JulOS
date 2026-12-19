using Base.Ui;

namespace JulOS.Store;

/// <summary>
/// What the docker app's entry says about an app, as the store's pages show it (the owner's yes of 19 December): the icon, the category, the homepage and the screenshots. Catalogue parts only; every picture is JulOS's own route (<see cref="StoreRules.MediaPath"/>), never a foreign address, and every
/// text of the entry (category, caption) is written as text. The pictures stand in boxes of a fixed size (<c>.store-shot</c>, the avatar), so nothing jumps when they arrive (SHELL-02).
/// </summary>
internal static class StoreFacts
{
    /// <summary>The lead of a tile: the app's picture in the place and the size of the themed icon, else the letter or symbol as before.</summary>
    public static IComponent TileLead(StoreApp a) =>
        a.HasIcon ? new El(Tag.Span, new Avatar(a.Label) { Image = StoreRules.MediaPath(a.Id), Square = true }).Class("app-lead") : new AppLead(a.Label, a.Symbol);

    /// <summary>The first card of an app's page: its icon (when there is one), its name and id, its category and its homepage as an external link.</summary>
    public static IComponent Head(ProposalView v)
    {
        var text = new List<IComponent> { new El(Tag.H2, new Text(v.Label)).Class("card-title"), new Muted(new Text(v.App)) };
        if (v.Category is { } category) text.Add(new Muted(new Say("store.category_line", ("category", category))));
        if (v.Homepage is { } homepage) text.Add(new El(Tag.Div, new LinkButton(homepage, "store.homepage", ButtonKind.Outline) { IconName = Ic.External, NewTab = true, Mini = true }).Class("cluster"));
        if (!v.HasIcon) return new Card(null, [.. text]);
        return new Card(null, new El(Tag.Div, new Avatar(v.Label) { Image = StoreRules.MediaPath(v.App), Square = true, Size = AvatarSize.Head }, new El(Tag.Div, [.. text])).Class("cluster"));
    }

    /// <summary>The screenshots as a small gallery of boxes of one size, each with its caption as plain text; null when the entry has none.</summary>
    public static IComponent? Gallery(ProposalView v)
    {
        if (v.Shots is not { Count: > 0 } shots) return null;
        var figures = shots.Select(s =>
        {
            var parts = new List<IComponent> { new El(Tag.Img).Set(Attr.Src, StoreRules.MediaPath(v.App, s.N)).Set(Attr.Alt, "").Set(Attr.Width, "160").Set(Attr.Height, "120").Set(Attr.Of("loading"), "lazy") };
            if (s.Caption is { } caption) parts.Add(new El(Tag.Figcaption, new Text(caption)).Class("muted"));
            return (IComponent)new El(Tag.Figure, [.. parts]).Class("store-shot");
        });
        return new Card("store.screenshots", new El(Tag.Div, [.. figures]).Class("cluster"));
    }
}
