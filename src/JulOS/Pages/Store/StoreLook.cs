using Base.Ui;

namespace JulOS.Store;

/// <summary>What the store's list and the page of one app share (C-14): an app's picture and banner and its one key. Every picture is JulOS's own route or the base's set, never a foreign address.</summary>
internal static class StoreLook
{
    /// <summary>The app's picture: the family's 3D picture of the one set (base decision 843), else the entry's icon through JulOS's route; null when there is none.</summary>
    public static string? Picture(string app, bool hasIcon) => JulOS.Desktop.FamilyPictures.For(app, null) ?? (hasIcon ? StoreRules.MediaPath(app) : null);

    /// <summary>Whether a banner of this app has a picture to stand on: a screenshot, or at least its own picture.</summary>
    public static bool Pictured(string app, IReadOnlyList<AppShot>? shots, bool hasIcon) => shots is { Count: > 0 } || Picture(app, hasIcon) is not null;

    /// <summary>
    /// A banner for an app: its first screenshot as a window on the category's colour, else its own picture, whole, on that colour (never blown up). With neither the plain card and the tags as a line of words.
    /// </summary>
    public static MediaHero Hero(string app, string title, string text, IReadOnlyList<AppShot>? shots, string? category, bool hasIcon, LinkButton? primary, LinkButton? secondary, MediaTag[] tags, string? back = null, MenuItem[]? menu = null, bool menuWideOnly = false)
    {
        var shot = shots is { Count: > 0 } ? StoreRules.MediaPath(app, shots[0].N) : null;
        var cover = shot is null ? Picture(app, hasIcon) : null;
        var bare = shot is null && cover is null;
        return new MediaHero(title, text)
        {
            Shot = shot, Tone = bare ? null : StoreShelves.Tone(category, app), Mark = cover, Primary = primary, Secondary = secondary,
            Tags = bare ? [] : tags, Facts = bare ? [.. tags.Select(t => t.Text)] : [], Back = back, BackWideOnly = true, Menu = menu ?? [], MenuWideOnly = menuWideOnly,
        };
    }

    /// <summary>Release notes as the lines the base's update parts show: one per line of the text, the list marks taken off.</summary>
    public static UpdateNoteLine[] Notes(string text) =>
        [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim().TrimStart('-', '*', '\u2022').Trim()).Where(x => x.Length > 0).Select(x => new UpdateNoteLine(UpdateNoteKind.Plain, x, null))];

    /// <summary>Key 1 of a row of "Installed" (the same choice as a card's, <see cref="Key"/>; the row's own part draws "Update"): where "Update" posts to, else the link key. One place, so another kind of key can take it over.</summary>
    public static (string? Post, LinkButton? Link) RowKey(StoreApp a)
    {
        if (StoreShelves.UpdateReady(a)) return a.RenewKeeps ? ("/store/" + a.Id + "/reinstall", null) : (null, UpdateOff(a.Id, ButtonKind.Outline));
        return (null, a.OpenAt is { } at ? new LinkButton(at, "store.open", ButtonKind.Outline) { IconName = Ic.External, NewTab = true, Mini = true, PhoneRound = true }
            : StoreShelves.Key(a) == AppKey.Connect ? new LinkButton("/store/" + a.Id + "/connect", "store.connect_app", ButtonKind.Outline) { IconName = Ic.Link, Mini = true, PhoneRound = true } : null);
    }

    /// <summary>"Update" in its place while the docker app does not keep the settings: off, the reason as its tooltip.</summary>
    public static LinkButton UpdateOff(string app, ButtonKind kind) =>
        new("/store/" + app + "/reinstall", "store.update", kind) { IconName = Ic.Refresh, Mini = true, PhoneRound = true, OffKey = "store.renew_waits" };

    /// <summary>The "⋮" of an app in a list, the same everywhere: open, what is new, history, connect, repair, remove; what cannot be done (now) is left out, the menu never is.</summary>
    public static Menu More(StoreApp a, bool busy = false)
    {
        var page = "/store/" + a.Id + "/install";
        List<MenuItem> menu = [];
        if (a.Installed && a.OpenAt is { } there) menu.Add(MenuItem.Link("store.open", there, Ic.External));
        if (a.About?.Notes is not null) menu.Add(MenuItem.Link("store.whats_new", page + "#notes", Ic.Info));
        if (a.LastInstall is not null) menu.Add(MenuItem.Link("store.history", page + "#history", Ic.Clock));
        if (!busy && a.Installed)
        {
            if (!a.Linked && !a.Foreign && StoreRules.Connectable(a.Id) && StoreShelves.Key(a) != AppKey.Connect) menu.Add(MenuItem.Link("store.connect_app", "/store/" + a.Id + "/connect", Ic.Link));
            if (!a.System)
            {
                var repair = MenuItem.Link("store.repair", "/store/" + a.Id + "/reinstall", Ic.Refresh, dialog: true);
                menu.Add(a.RenewKeeps ? repair : repair.Off());
                menu.Add(MenuItem.Link("store.remove", "/store/" + a.Id + "/uninstall", Ic.Trash, dialog: true));
            }
        }
        if (menu.Count == 0 || !a.Installed) menu.Insert(0, MenuItem.Link("store.details", page, Ic.Info));
        return new Menu("shell.head_more", [.. menu]);
    }

    /// <summary>
    /// The one key of an app in the list. Install and Connect are small forms that start the job at once with the proposed address (decision 118); for an app that gets a strong right or access to Docker the key leads to its page instead, where that is said first (decision 117). Update rolls out
    /// the store's version (a step the button itself confirms, AUTH-15).
    /// </summary>
    public static IComponent? Key(StoreApp a)
    {
        var page = "/store/" + a.Id + "/install";
        var look = a.DockerAccess || (a.Rights ?? []).Any(StoreRules.IsStrong);
        return StoreShelves.Key(a) switch
        {
            AppKey.Progress => new LinkButton("/store/installs/" + a.LastInstall!.Value.ToString("D"), "store.progress", ButtonKind.Outline) { IconName = Ic.Clock, Mini = true, PhoneRound = true },
            AppKey.Install => look ? new LinkButton(page, "store.install", ButtonKind.Primary) { IconName = "download", Mini = true, PhoneRound = true }
                : new PostButton("/store/" + a.Id + "/install", "store.install") { Kind = ButtonKind.Primary, Mini = true, PhoneRound = true, IconName = "download", Fields = [("quick", "1")] },
            AppKey.Connect => look ? new LinkButton("/store/" + a.Id + "/connect", "store.connect_app", ButtonKind.Primary) { IconName = Ic.Link, Mini = true, PhoneRound = true }
                : new PostButton("/store/" + a.Id + "/connect", "store.connect_app") { Kind = ButtonKind.Primary, Mini = true, PhoneRound = true, IconName = Ic.Link, Fields = [("quick", "1")] },
            AppKey.Update when !a.RenewKeeps => UpdateOff(a.Id, ButtonKind.Primary),
            AppKey.Update => new PostButton("/store/" + a.Id + "/reinstall", "store.update") { Kind = ButtonKind.Primary, Mini = true, PhoneRound = true, IconName = Ic.Refresh, Confirms = Reinstall.Purpose },
            AppKey.Open => new LinkButton(a.OpenAt!, "store.open", ButtonKind.Outline) { IconName = Ic.External, NewTab = true, Mini = true, PhoneRound = true },
            _ => null,
        };
    }
}

/// <summary>A category as text in the person's language; a word nobody knows stands as it came.</summary>
internal sealed class CategoryText(string category) : IComponent
{
    public void Write(ref Html h)
    {
        if (StoreCategories.TextKey(category) is { } key) h.T(key); else h.Text(category);
    }
}
