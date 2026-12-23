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
    /// A banner for an app: its first screenshot as a window on the category's colour, else its own picture as the darkened ground (the tags and the way back are glass: they need a picture behind them). With neither the plain card, the tags as a line of words and no way back inside (the page's head has it).
    /// </summary>
    public static MediaHero Hero(string app, string title, string text, IReadOnlyList<AppShot>? shots, string? category, bool hasIcon, LinkButton? primary, LinkButton? secondary, MediaTag[] tags, string? back = null, MenuItem[]? menu = null)
    {
        var shot = shots is { Count: > 0 } ? StoreRules.MediaPath(app, shots[0].N) : null;
        var cover = shot is null ? Picture(app, hasIcon) : null;
        var bare = shot is null && cover is null;
        return new MediaHero(title, text)
        {
            Shot = shot, Tone = shot is null ? null : StoreShelves.Tone(category, app), Image = cover, Primary = primary, Secondary = secondary,
            Tags = bare ? [] : tags, Facts = bare ? [.. tags.Select(t => t.Text)] : [], Back = bare ? null : back, BackWideOnly = true, Menu = menu ?? [],
        };
    }

    /// <summary>Release notes as the lines the base's update parts show: one per line of the text, the list marks taken off.</summary>
    public static UpdateNoteLine[] Notes(string text) =>
        [.. text.Split('\n', StringSplitOptions.RemoveEmptyEntries).Select(x => x.Trim().TrimStart('-', '*', '\u2022').Trim()).Where(x => x.Length > 0).Select(x => new UpdateNoteLine(UpdateNoteKind.Plain, x, null))];

    /// <summary>
    /// The one key of an app in the list. Install and Connect are small forms that start the job at once with the proposed address (decision 118); for an app that gets a strong right or access to Docker the key leads to its page instead, where that is said first (decision 117). Update and Repair roll out
    /// the store's version (a step the button itself confirms, AUTH-15).
    /// </summary>
    public static IComponent? Key(StoreApp a)
    {
        var page = "/store/" + a.Id + "/install";
        var look = a.DockerAccess || (a.Rights ?? []).Any(StoreRules.IsStrong);
        return StoreShelves.Key(a) switch
        {
            AppKey.Progress => new LinkButton("/store/installs/" + a.LastInstall!.Value.ToString("D"), "store.progress", ButtonKind.Outline) { IconName = Ic.Clock, Mini = true },
            AppKey.Install => look ? new LinkButton(page, "store.install", ButtonKind.Primary) { IconName = "download", Mini = true }
                : new PostButton("/store/" + a.Id + "/install", "store.install") { Kind = ButtonKind.Primary, IconName = "download", Fields = [("quick", "1")] },
            AppKey.Connect => look ? new LinkButton("/store/" + a.Id + "/connect", "store.connect_app", ButtonKind.Primary) { IconName = Ic.Link, Mini = true }
                : new PostButton("/store/" + a.Id + "/connect", "store.connect_app") { Kind = ButtonKind.Primary, IconName = Ic.Link, Fields = [("quick", "1")] },
            AppKey.Update => new PostButton("/store/" + a.Id + "/reinstall", "store.update") { Kind = ButtonKind.Primary, IconName = "upload", Confirms = Reinstall.Purpose },
            AppKey.Open => new LinkButton(a.OpenAt!, "store.open", ButtonKind.Outline) { IconName = Ic.External, NewTab = true, Mini = true },
            AppKey.Repair => new PostButton("/store/" + a.Id + "/reinstall", "store.repair") { Kind = ButtonKind.Outline, IconName = Ic.Refresh, Confirms = Reinstall.Purpose },
            _ => null,
        };
    }
}
