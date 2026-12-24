namespace JulOS.Desktop;

/// <summary>An app of the centre as the desktop knows it: its id, its name, the address it opens at (an origin with a slash) and the roles it offers.</summary>
/// <summary>An app with a tile. <see cref="LinkId"/> is the id kept with its live link (<c>app_links.app_id</c>), the ONLY thing an app is recognised by; <see cref="Slug"/> is the name its picture is looked up by (the link's id, else the client id of a standard client).</summary>
public sealed record DeskApp(Guid Id, string Name, string Href, string? LinkId = null, string? Slug = null);

/// <summary>What the desk keeps in memory (docs/DECISIONS.md 61): the origins a window may show, the apps with an address, who holds a role where, and the owner of the centre.</summary>
public sealed record DeskSnapshot(IReadOnlyList<string> Origins, IReadOnlyList<DeskApp> Apps, IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> Members, Guid? Owner, Guid? Remote = null)
{
    public static DeskSnapshot Empty { get; } = new([], [], new Dictionary<Guid, IReadOnlySet<Guid>>(), null);
}
