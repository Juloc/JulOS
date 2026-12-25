using Base.Ui;
using JulOS.Links;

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
    public static MediaHero Hero(string app, string title, string text, IReadOnlyList<AppShot>? shots, string? category, bool hasIcon, LinkButton? primary, LinkButton? secondary, MediaTag[] tags, string? back = null, MenuItem[]? menu = null, bool menuWideOnly = false, IComponent? key = null)
    {
        var shot = shots is { Count: > 0 } ? StoreRules.MediaPath(app, shots[0].N) : null;
        var cover = shot is null ? Picture(app, hasIcon) : null;
        var bare = shot is null && cover is null;
        return new MediaHero(title, text)
        {
            Shot = shot, Tone = bare ? null : StoreShelves.Tone(category, app), Mark = cover, Primary = primary, PrimaryKey = key, Secondary = secondary,
            Tags = bare ? [] : tags, Facts = bare ? [.. tags.Select(t => t.Text)] : [], Back = back, BackWideOnly = true, Menu = menu ?? [], MenuWideOnly = menuWideOnly,
        };
    }

    /// <summary>Release notes as the lines the base's update parts show: one per line of the text, the list marks taken off.</summary>
    public static UpdateNoteLine[] Notes(string text) =>
        [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim().TrimStart('-', '*', '\u2022').Trim()).Where(x => x.Length > 0).Select(x => new UpdateNoteLine(UpdateNoteKind.Plain, x, null))];

    /// <summary>The words of the one right an app lacks ("Grant Google"), or null when it lacks none or several: then the tap is on the app's page, which names them.</summary>
    public static string? FreeKey(IReadOnlyList<string>? missing) =>
        missing is [var one] && one is LinkRules.Google or LinkRules.Vault or LinkRules.Hosts or LinkRules.Agent or LinkRules.Updates or LinkRules.AiHost ? "store.free." + one : null;

    /// <summary>The key that grants that one right from a list: the same step as the button on the app's page.</summary>
    private static PostButton? Free(StoreApp a, string from) => FreeKey(a.Grant) is { } words
        ? new PostButton("/store/" + a.Id + "/grant", words) { Kind = ButtonKind.Outline, IconName = Ic.Key, Mini = true, PhoneRound = true, Fields = [("back", from)] }
        : null;

    /// <summary>
    /// Key 1 of a row of "Installed": while the app updates or waits, and while an update waits, the key that shows its job (<see cref="StoreKeys"/>, the row's own part takes it in every state); else the link key "Open" or "Connect". <paramref name="live"/>: the list's live region asks (the page stays),
    /// so the key of an app that has just updated stays the same key and says "Open" itself; a page that is loaded shows the plain link.
    /// </summary>
    public static (IComponent? Job, LinkButton? Link) RowKey(StoreApp a, StoreView view, bool live)
    {
        var facts = KeyFacts.Of(a, view);
        if (facts.Busy || facts.Update || live && facts.JustDone(view.Now)) return (StoreKeys.Key(facts, KeyPlace.Rows, [("back", "installed")]), null);
        if (Free(a, "installed") is { } free) return (free, null);          // "Open" stays among the further actions
        return (null, a.OpenAt is { } at ? new LinkButton(at, "store.open", ButtonKind.Outline) { IconName = Ic.Window, NewTab = true, InDesk = true, Mini = true, PhoneRound = true }
            : StoreShelves.Key(a) == AppKey.Connect ? new LinkButton("/store/" + a.Id + "/connect", "store.connect_app", ButtonKind.Outline) { IconName = Ic.Link, Mini = true, PhoneRound = true } : null);
    }

    /// <summary>"Update" in its place while the docker app does not keep the settings: off, the reason as its tooltip.</summary>
    public static LinkButton UpdateOff(string app, ButtonKind kind) =>
        new("/store/" + app + "/reinstall", "store.update", kind) { IconName = Ic.Refresh, Mini = true, PhoneRound = true, OffKey = "store.renew_waits" };

    /// <summary>The action beside "Open" (which opens a window of the desk, base decision 1049): the same app in a new tab.</summary>
    public static MenuItem OpenInTab(string at) => MenuItem.Link("store.open_tab", at, Ic.External) with { NewTab = true };

    /// <summary>
    /// What can be done with an app in a list beside its one key, the same everywhere (base decisions 1071 and 1072: each stands as a key where there is room, else as a line of the "⋯"), in the order a person needs it: open, what is new, new tab, history, connect, repair,
    /// remove. What the one key already does (<paramref name="main"/>) is left out, and so is what cannot be done (now). "Remove" always stays in the "⋯" (<c>DangerInMenu</c> of the list).
    /// </summary>
    public static MenuItem[] Actions(StoreApp a, MainKey main, bool busy = false)
    {
        var page = "/store/" + a.Id + "/install";
        List<MenuItem> more = [];
        if (a.Installed && a.OpenAt is { } there && main != MainKey.Open) more.Add(MenuItem.Link("store.open", there, Ic.Window) with { NewTab = true, InDesk = true });
        if (a.About?.Notes is not null) more.Add(MenuItem.Link("store.whats_new", page + "#notes", Ic.Info));
        if (a.Installed && a.OpenAt is { } tab) more.Add(OpenInTab(tab));
        if (a.LastInstall is not null) more.Add(MenuItem.Link("store.history", page + "#history", Ic.Clock));
        if (!busy && a.Installed)
        {
            if (!a.Linked && !a.Foreign && StoreRules.Connectable(a.Id) && StoreShelves.Key(a) != AppKey.Connect) more.Add(MenuItem.Link("store.connect_app", "/store/" + a.Id + "/connect", Ic.Link));
            if (!a.System)
            {
                var repair = MenuItem.Link("store.repair", "/store/" + a.Id + "/reinstall", Ic.Refresh, dialog: true);
                more.Add(a.RenewKeeps ? repair : repair.Off());
                more.Add(MenuItem.Link("store.remove", "/store/" + a.Id + "/uninstall", Ic.Trash, danger: true, dialog: true));
            }
        }
        if (main != MainKey.Page && (more.Count == 0 || !a.Installed || busy)) more.Insert(0, MenuItem.Link("store.details", page, Ic.Info));
        return [.. more];
    }

    /// <summary>What the one key of a plate does, so that <see cref="Actions"/> does not offer it twice.</summary>
    public static MainKey PlateMain(StoreApp a, StoreView view)
    {
        var facts = KeyFacts.Of(a, view);
        if (facts.Busy) return MainKey.Other;
        return StoreShelves.Key(a) switch
        {
            AppKey.Open => FreeKey(a.Grant) is null ? MainKey.Open : MainKey.Other,
            AppKey.Install => facts.Look ? MainKey.Page : MainKey.Other,
            _ => MainKey.Other,
        };
    }

    /// <summary>
    /// The one key of an app in the list. Install and Update are keys that show their job in themselves (<see cref="StoreKeys"/>): Install starts at once with the proposed address (decision 118), Update is a step the key itself confirms (AUTH-15). For an app that gets a strong right
    /// or access to Docker the key leads to its page instead, where that is said first (decision 117). Connect stays a small form, Open a link.
    /// </summary>
    public static IComponent? Key(StoreApp a, StoreView view, IReadOnlyList<(string Name, string Value)> back)
    {
        var facts = KeyFacts.Of(a, view);
        if (facts.Busy) return StoreKeys.Key(facts, KeyPlace.Cards, back);
        var page = "/store/" + a.Id + "/install";
        if (StoreShelves.Key(a) == AppKey.Open && Free(a, "store") is { } free) return free;          // the one thing to do next; "Open" stays among the further actions
        return StoreShelves.Key(a) switch
        {
            AppKey.Install => facts.Look ? new LinkButton(page, "store.install", ButtonKind.Primary) { IconName = "download", Mini = true, PhoneRound = true } : StoreKeys.Key(facts, KeyPlace.Cards, back),
            AppKey.Connect => facts.Look ? new LinkButton("/store/" + a.Id + "/connect", "store.connect_app", ButtonKind.Primary) { IconName = Ic.Link, Mini = true, PhoneRound = true }
                : new PostButton("/store/" + a.Id + "/connect", "store.connect_app") { Kind = ButtonKind.Primary, Mini = true, PhoneRound = true, IconName = Ic.Link, Fields = [("quick", "1")] },
            AppKey.Update => StoreKeys.Key(facts, KeyPlace.Cards, back),
            AppKey.Open => new LinkButton(a.OpenAt!, "store.open", ButtonKind.Outline) { IconName = Ic.Window, NewTab = true, InDesk = true, Mini = true, PhoneRound = true },
            _ => null,
        };
    }
}

/// <summary>The one key of a row or plate, as far as the further actions care: "Open", the app's page, or anything else.</summary>
internal enum MainKey { Other, Open, Page }

/// <summary>A category as text in the person's language; a word nobody knows stands as it came.</summary>
internal sealed class CategoryText(string category) : IComponent
{
    public void Write(ref Html h)
    {
        if (StoreCategories.TextKey(category) is { } key) h.T(key); else h.Text(category);
    }
}
