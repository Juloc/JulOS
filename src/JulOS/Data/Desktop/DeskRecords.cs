namespace JulOS.Desktop;

/// <summary>An app of the centre as the desktop knows it: its id, its name, the address it opens at (an origin with a slash) and the roles it offers.</summary>
public sealed record DeskApp(Guid Id, string Name, string Href);

/// <summary>What the desk keeps in memory (docs/DECISIONS.md 61): the origins a window may show, the apps with an address, who holds a role where, and the owner of the centre.</summary>
public sealed record DeskSnapshot(IReadOnlyList<string> Origins, IReadOnlyList<DeskApp> Apps, IReadOnlyDictionary<Guid, IReadOnlySet<Guid>> Members, Guid? Owner, Guid? Remote = null)
{
    public static DeskSnapshot Empty { get; } = new([], [], new Dictionary<Guid, IReadOnlySet<Guid>>(), null);
}
