using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web.Desk;
using JulOS.Access;
using JulOS.Hub;
using JulOS.Links;
using JulOS.Tools;
using Npgsql;

namespace JulOS.Desktop;

/// <summary>
/// What the desktop needs to know without asking the database in a request (docs/DECISIONS.md 61, the pattern of <see cref="OwnerMemory"/>): the origins of the apps a window may show (<c>DeskOptions.AppOrigins</c> is a synchronous function, SEC-02), the apps with the address they open at
/// and who holds a role in which (the apps of the search and of the grid). It is loaded at the start, again whenever a link, an install or a sign-in client changes (<see cref="Poke"/>, which the worker acts on a moment later, so the change has committed) and every 20 seconds
/// (<see cref="DeskMemoryWorker"/>), so a change made anywhere else shows within that time. It is NO guard: it only chooses what a person SEES as a tile; an app still decides who may sign in, and a stale list can only show a tile too much or too little for a few seconds.
/// </summary>
public sealed class DeskMemory
{
    private volatile DeskSnapshot _snapshot = DeskSnapshot.Empty;
    private readonly SemaphoreSlim _wake = new(0, int.MaxValue);

    public DeskSnapshot Snapshot => _snapshot;

    /// <summary>The origins a window may show: the list <c>DeskOptions.AppOrigins</c> hands to the base (it checks each again).</summary>
    public IReadOnlyList<string> Origins() => _snapshot.Origins;

    /// <summary>The desk's id of the linked Remote app, null when none is linked.</summary>
    public string? RemoteApp => _snapshot.Remote?.ToString("D");

    /// <summary>Something changed that the desk shows: the worker loads again soon.</summary>
    public void Poke() => _wake.Release();

    internal Task<bool> WaitAsync(TimeSpan time, CancellationToken ct) => _wake.WaitAsync(time, ct);

    /// <summary>The apps a person has a tile for: the apps they have a role in (the owner of the centre: every app that is on) and JulOS's own places they may open, with the names in their language. At most one tile per id.</summary>
    public IReadOnlyList<AppEntry> AppsFor(Caller caller)
    {
        var snap = _snapshot;
        var owner = snap.Owner == caller.UserId;
        var lang = caller.Language == "de" ? "de" : "en";
        var list = new List<AppEntry>();
        snap.Members.TryGetValue(caller.UserId, out var mine);
        foreach (var place in DeskPlaces.All)
            if ((!place.OwnerOnly || owner) && (!place.NeedsRole || owner || mine is not null)) list.Add(new AppEntry(place.Id, place.Name.For(lang), DeskPlaces.IconHref, place.Href, place.Keywords, Symbol: place.Symbol, ImageHref: place.Picture is null ? null : Base.Web.FamilyIcons.Path(place.Picture)));   // the 3D picture of the owner's set where one exists (base decision 838)
        foreach (var app in snap.Apps)
            if (owner || mine is not null && mine.Contains(app.Id)) list.Add(new AppEntry(app.Id.ToString("D"), app.Name, DeskPaths.Icon(app.Id.ToString("D")), app.Href, ImageHref: FamilyPictures.For(null, app.Href)));          // the app's real icon through the base's icon door (the base's decision 414)
        return list;
    }

    /// <summary>Where the icon door of the base (<c>DeskOptions.AppIcons</c>, the base's decision 414) fetches the real icon of an app: the origin from memory, never from a request. Null for an id that is no app of the desk (the base then answers 404).</summary>
    public ForeignAppIcon? IconFor(string id)
    {
        if (!Guid.TryParse(id, out var guid)) return null;
        var app = _snapshot.Apps.FirstOrDefault(a => a.Id == guid);
        return app is null ? null : new ForeignAppIcon(app.Href.TrimEnd('/'));
    }

    public async Task LoadAsync(NpgsqlDataSource db, CancellationToken ct)
    {
        var origins = await AppOrigins.ReadAsync(db, ct);
        // an app opens at the address of its link, else at the origin of its first return address; an app with neither has no tile
        var rows = await db.QueryAsync("""
            select a.id, a.name, l.origin, a.redirect_uris[1], coalesce(l.app_id = 'remote' and c.revoked_at is null, false)
            from oidc_apps a left join app_links l on l.oidc_app_id = a.id left join connected_apps c on c.id = l.connected_app_id where a.enabled order by lower(a.name), a.id
            """,
            r => (Id: r.GetGuid(0), Name: r.GetString(1), Origin: r.IsDBNull(2) ? null : r.GetString(2), Redirect: r.IsDBNull(3) ? null : r.GetString(3), Remote: r.GetBoolean(4)), ct);
        var apps = new List<DeskApp>();
        foreach (var row in rows)
        {
            var origin = ToolRules.OriginOf(row.Origin) ?? ToolRules.OriginOf(row.Redirect);
            if (origin is not null && apps.All(a => a.Id != row.Id)) apps.Add(new DeskApp(row.Id, row.Name, origin + "/"));
        }
        var roles = await db.QueryAsync("select r.user_id, r.app_id from oidc_roles r join oidc_apps a on a.id = r.app_id where r.role = any(a.roles)", r => (User: r.GetGuid(0), App: r.GetGuid(1)), ct);
        var members = roles.GroupBy(x => x.User).ToDictionary(g => g.Key, g => (IReadOnlySet<Guid>)g.Select(x => x.App).ToHashSet());
        var owner = await db.ScalarAsync<Guid?>($"select ({IssuerOwner.IdSql})", ct);
        // the live link that names the family's Remote app: its sessions are the remote group of the taskbar, and its window may use the microphone and sound (base decision 966)
        var remote = rows.Where(r => r.Remote && apps.Any(a => a.Id == r.Id)).Select(r => (Guid?)r.Id).FirstOrDefault();
        _snapshot = new DeskSnapshot(origins, apps, members, owner, remote);
    }
}
