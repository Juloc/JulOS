using Base.Core;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>An install as its page shows it: the row, where the owner answers a question at the docker app (its address and the relative one the docker app gave, null when nothing is asked) and whether the app is linked now.</summary>
public sealed record InstallDetail(InstallRow Row, string? AnswerUrl, bool Linked);

/// <summary>The progress page's read (decision 37: the docker app does the work and shows it, JulOS shows what the store kept of the job). Three statements in one batch; the owner alone.</summary>
[NoTool("the store is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ReadInstall : Service<Guid, InstallDetail>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<InstallDetail>> Run(Call<Guid> c)
    {
        var batch = c.Sql.Batch();
        var owner = batch.Add(StoreErrors.IsOwnerSql, r => r.GetBoolean(0), c.UserId);
        var row = batch.Add($"select {StoreStore.Columns} from store_installs where id = $1", StoreStore.Read, c.In);
        var config = batch.Add(StoreSettings.ConfigSql, StoreSettings.ReadRow);
        var linked = batch.Add("""
            select 1 from store_installs i join app_links l on lower(l.origin) = lower(i.origin) join connected_apps a on a.id = l.connected_app_id
            where i.id = $1 and a.key_hash is not null and a.revoked_at is null
            """, r => r.GetInt32(0), c.In);
        await batch.RunAsync(c.Ct);
        if (!owner.Items.Single()) return CentreErrors.OwnerOnly;
        if (row.Items.Count == 0) return StoreErrors.NotThere;
        var found = row.Items[0];
        // the docker app's own page answers its question; the address it gave is relative, so it is joined to the address of the setting (and to nothing else)
        var answer = found.AnswerHref is { } href && href.StartsWith('/') && !href.StartsWith("//") && StoreSettings.Parse(config.Items).DockerOrigin is { } origin ? origin + href : null;
        return new InstallDetail(found, answer, linked.Items.Count > 0);
    }
}
