using Base.Core;
using Base.Data;
using Base.Service;
using Base.Ui;
using Base.Web.Desk;
using JulOS.Store;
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

    /// <summary>A Google client is stored and at least one live link holds the right <c>google</c>: only then there is anything to disconnect, and the settings offer "Google trennen".</summary>
    public bool GoogleInUse { get; private set; }

    /// <summary>The desk's id of the linked Remote app, null when none is linked.</summary>
    public string? RemoteApp => _snapshot.Remote?.ToString("D");

    /// <summary>Something changed that the desk shows: the worker loads again soon.</summary>
    public void Poke() => _wake.Release();

    internal Task<bool> WaitAsync(TimeSpan time, CancellationToken ct) => _wake.WaitAsync(time, ct);

    /// <summary>The apps a person has a tile for: the apps they have a role in (the owner of the centre: every app that is on) and JulOS's own places they may open, with the names in their language. At most one tile per id.</summary>
    public IReadOnlyList<AppEntry> AppsFor(Caller caller) => DeskTiles.For(_snapshot, caller.UserId, LanguageOf(caller), StorePictures, _names);

    private Func<Caller, string>? _language;

    /// <summary>The host hands over the texts once the services exist: then the language of a person who follows the browser is the browser's, as the page's texts are.</summary>
    public void Bind(TextCatalog texts, IHttpContextAccessor http) => _language = caller => texts.For(caller.Language, http.HttpContext?.Request.Headers.AcceptLanguage).Language;

    /// <summary>"de" or "en", the language of this person's page.</summary>
    public string LanguageOf(Caller caller) => (_language?.Invoke(caller) ?? caller.Language) == "de" ? "de" : "en";

    private readonly Lock _namesGate = new();
    private volatile IReadOnlyDictionary<string, AppSummary> _names = new Dictionary<string, AppSummary>(StringComparer.Ordinal);

    /// <summary>The names per language of the docker app's entries (by the app's id), from every read of its catalog. An entry without names keeps what was known of it.</summary>
    public void RememberNames(IEnumerable<DockerApp> apps)
    {
        lock (_namesGate)
        {
            var next = new Dictionary<string, AppSummary>(_names, StringComparer.Ordinal);
            foreach (var a in apps) if (a.Labels is { } l && (next.Count < 1000 || next.ContainsKey(a.Id))) next[a.Id] = l;
            _names = next;
        }
    }

    /// <summary>
    /// The name a person is shown for an app, the ONE way for every page: the store entry's name in their language when the app is the entry's by its id (kept with its link), else the name of the connection without its address, the address again only where two apps would share a name
    /// (<see cref="AppNames"/>). Never a guess from the name.
    /// </summary>
    public string NameOf(Guid app, string fallback, Caller caller)
    {
        var language = LanguageOf(caller);
        var apps = _snapshot.Apps;
        var at = -1;
        for (var i = 0; i < apps.Count; i++) if (apps[i].Id == app) { at = i; break; }
        if (at < 0) return fallback;
        return AppNames.Shown([.. apps.Select(a => (new AppEntry(a.Id.ToString("D"), DeskTiles.StoreName(_names, a.LinkId, language) ?? a.Name, "", a.Href), (string?)a.Href))])[at].Name;
    }

    /// <summary>
    /// The names per language of one entry as every page of the store says them: the entry's own, and where it gives none for a language the name the app has on the desk (its connection's, found by the app id of its link; two links of one
    /// id say nothing). Null: neither is known, the entry's plain label stands.
    /// </summary>
    public AppSummary? NamesOf(string? app) => app is null ? null : DeskTiles.NamesOf(_names.GetValueOrDefault(app), _snapshot.Apps, app);

    /// <summary>The name for a link's app id in the person's language (<see cref="NamesOf"/>), or null when there is none.</summary>
    public string? StoreName(string? appId, Caller caller) => NamesOf(appId) is { } n ? LanguageOf(caller) == "de" ? n.De : n.En : null;

    /// <summary>The connected machines app the person has a tile for, which stands in the place of JulOS's own tile; null: none, the built-in place stays.</summary>
    public Guid? MachinesAppFor(Guid person) => DeskTiles.MachinesApp(_snapshot, person)?.Id;

    /// <summary>The ids of the store apps the docker app has a picture of, as the updates worker last read them; the pictures are the owner's to fetch.</summary>
    public IReadOnlySet<string> StorePictures { get; set; } = new HashSet<string>();

    /// <summary>Where the icon door of the base (<c>DeskOptions.AppIcons</c>, the base's decision 414) fetches the real icon of an app: the origin from memory, never from a request. Null for an id that is no app of the desk (the base then answers 404).</summary>
    /// <summary>The addresses (each an origin and a slash) of the apps with these sign-in clients.</summary>
    public IReadOnlyList<string> AddressesOf(IReadOnlyCollection<Guid> apps) => [.. _snapshot.Apps.Where(a => apps.Contains(a.Id)).Select(a => a.Href)];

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
            select a.id, a.name, l.origin, a.redirect_uris[1], coalesce(l.app_id = 'remote' and c.revoked_at is null, false), case when c.revoked_at is null then l.app_id end, a.kind, a.client_id
            from oidc_apps a left join app_links l on l.oidc_app_id = a.id left join connected_apps c on c.id = l.connected_app_id where a.enabled order by lower(a.name), a.id
            """,
            r => (Id: r.GetGuid(0), Name: r.GetString(1), Origin: r.IsDBNull(2) ? null : r.GetString(2), Redirect: r.IsDBNull(3) ? null : r.GetString(3), Remote: r.GetBoolean(4), LinkId: r.IsDBNull(5) ? null : r.GetString(5), Slug: r.GetString(6) == "standard" ? r.GetString(7) : null), ct);
        var apps = new List<DeskApp>();
        foreach (var row in rows)
        {
            var origin = ToolRules.OriginOf(row.Origin) ?? ToolRules.OriginOf(row.Redirect);
            if (origin is null || apps.Any(a => a.Id == row.Id)) continue;
            var link = rows.Where(r => r.Id == row.Id && r.LinkId is not null).Select(r => r.LinkId).OrderByDescending(DeskTiles.IsMachines).FirstOrDefault();
            apps.Add(new DeskApp(row.Id, row.Name, origin + "/", link, link ?? row.Slug));
        }
        var roles = await db.QueryAsync("select r.user_id, r.app_id from oidc_roles r join oidc_apps a on a.id = r.app_id where r.role = any(a.roles)", r => (User: r.GetGuid(0), App: r.GetGuid(1)), ct);
        var members = roles.GroupBy(x => x.User).ToDictionary(g => g.Key, g => (IReadOnlySet<Guid>)g.Select(x => x.App).ToHashSet());
        var owner = await db.ScalarAsync<Guid?>($"select ({IssuerOwner.IdSql})", ct);
        // the live link that names the family's Remote app: its sessions are the remote group of the taskbar, and its window may use the microphone and sound (base decision 966)
        var remote = rows.Where(r => r.Remote && apps.Any(a => a.Id == r.Id)).Select(r => (Guid?)r.Id).FirstOrDefault();
        _snapshot = new DeskSnapshot(origins, apps, members, owner, remote);
        GoogleInUse = await db.ScalarAsync<bool>("select exists (select 1 from google_client) and exists (select 1 from connected_apps where key_hash is not null and revoked_at is null and 'google' = any(scopes))", ct);
    }
}
