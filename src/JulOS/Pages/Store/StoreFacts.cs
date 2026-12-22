using Base.Ui;

namespace JulOS.Store;

/// <summary>
/// What the docker app's entry says about an app, as the store's pages show it (the owner's yes of 19 December): the icon, the category, the homepage and the screenshots. Catalogue parts only; every picture is JulOS's own route (<see cref="StoreRules.MediaPath"/>), never a foreign address, and every
/// text of the entry (category, caption) is written as text. The pictures carry a fixed width and height, so nothing jumps when they arrive (SHELL-02).
/// </summary>
internal static class StoreFacts
{
    /// <summary>The lead of a tile: the app's picture in the place and the size of the themed icon, else the letter or symbol as before.</summary>
    public static IComponent TileLead(StoreApp a) =>
        JulOS.Desktop.FamilyPictures.For(a.Id, null) is null && a.HasIcon ? new Avatar(a.Label) { Image = StoreRules.MediaPath(a.Id), Square = true, Size = AvatarSize.Small } : new AppLead(a.Label, a.Symbol) { Image = JulOS.Desktop.FamilyPictures.For(a.Id, null) };      // a family app: its 3D picture of the one set (base decision 843)

    /// <summary>The screenshots as a small gallery of images of one size (the width and height of the image itself, no style of the app), each with its caption as plain text; null when the entry has none.</summary>
    public static IComponent? Gallery(ProposalView v)
    {
        if (v.Shots is not { Count: > 0 } shots) return null;
        var figures = shots.Select(s =>
        {
            var parts = new List<IComponent> { new El(Tag.Img).Set(Attr.Src, StoreRules.MediaPath(v.App, s.N)).Set(Attr.Alt, "").Set(Attr.Width, "160").Set(Attr.Height, "120").Set(Attr.Of("loading"), "lazy") };
            if (s.Caption is { } caption) parts.Add(new El(Tag.Figcaption, new Text(caption)));
            return (IComponent)new El(Tag.Figure, [.. parts]);
        });
        return new Card("store.screenshots", new El(Tag.Div, [.. figures]).Class("cluster"));
    }
}
