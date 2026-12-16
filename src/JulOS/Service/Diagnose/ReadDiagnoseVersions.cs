using Base.Core;
using Base.Data;
using Base.Service;
using Base.Web;
using JulOS.Desktop;
using JulOS.Hub;
using JulOS.Store;

namespace JulOS.Diagnose;

/// <summary>
/// The versions part of the diagnose page (the owner of the centre alone, read only): JulOS's own version and base, and for every linked app the store knows by its id the version it tells in its
/// <c>/api/about</c> against the version of the store's catalog. Two outside reads (the docker app's catalog, the about of each app, at most <see cref="MaxApps"/>, all at once, 5 seconds each), so the page asks
/// for this in a part of fixed height and never waits for it. A read that fails leaves the line without a version, never with a guess. The versions of the docker app and of Caddy have no source here
/// (the catalog lists the apps, not the two that run the install), so they are not shown.
/// </summary>
[NoTool("the diagnose page is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ReadDiagnoseVersions(DockerAppClient docker, AboutClient about, AppInfo info) : Service<None, DiagVersions>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    public const int MaxApps = 12;

    /// <summary>The live links that name a store app, newest first, with the name the app gave when it linked (the label when the catalog is not there).</summary>
    public const string LinksSql = """
        select l.app_id, a.origin, a.name from app_links l join connected_apps a on a.id = l.connected_app_id
        where l.app_id is not null and a.key_hash is not null and a.revoked_at is null order by l.linked_at desc
        """;

    protected override async ValueTask<Result<DiagVersions>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var owner = batch.Add(StoreErrors.IsOwnerSql, r => r.GetBoolean(0), c.UserId);
        var live = batch.Add(LinksSql, r => (App: r.GetString(0), Origin: r.GetString(1), Name: r.GetString(2)));
        var config = batch.Add(StoreSettings.ConfigSql, StoreSettings.ReadRow);
        await batch.RunAsync(c.Ct);
        if (!owner.Items.Single()) return CentreErrors.OwnerOnly;

        IReadOnlyList<DockerApp>? catalog = null;
        try { catalog = (await (await docker.OpenAsync(StoreSettings.Parse(config.Items), c.Ct)).AppsAsync(c.Ct)).Apps; }
        catch (DockerAppException) { }          // the page says the catalog could not be read; the running versions still show

        var links = live.Items.DistinctBy(l => l.App).Take(MaxApps).ToList();
        var seen = await Task.WhenAll(links.Select(l => about.VersionsAsync(l.Origin, c.Ct)));
        var apps = new List<DiagVersion>();
        for (var i = 0; i < links.Count; i++)
        {
            var entry = catalog?.FirstOrDefault(a => a.Id == links[i].App);
            apps.Add(new DiagVersion(entry?.Label ?? links[i].Name, seen[i]?.Version, seen[i]?.Base, entry?.Version, seen[i] is not null));
        }
        return new DiagVersions(info.Version, info.BaseVersion, [.. apps.OrderBy(a => a.Name, StringComparer.OrdinalIgnoreCase)], catalog is not null);
    }
}
