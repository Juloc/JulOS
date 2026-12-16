using Base.Core;
using Base.Service;
using JulOS.Backup;
using JulOS.Errors;
using JulOS.Hub;

namespace JulOS.Diagnose;

/// <summary>
/// The diagnose page reads (the owner of the centre alone, decision 18): the links of the connected apps (with whether each app answered its last read, from memory), the backup (the settings, what the last runs said, whether the recovery key is confirmed) and the newest error groups of all apps, in ONE trip to
/// the database. Nothing here calls another server: Caddy's setup state and the versions of the apps are their own parts of the page (<see cref="ReadDiagnoseVersions"/>, <see cref="ReadDomainSetup"/>), so a slow
/// outside answer never holds the page back (PERF-01, SHELL-02). Read only; nothing is written.
/// </summary>
[NoTool("the diagnose page is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ReadDiagnose(TimeProvider clock, JulOS.Desktop.AboutMemory about) : Service<None, DiagnoseView>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    public const string LinksSql = """
        select a.id, a.name, a.origin, l.app_id, a.linked_at, a.revoked_at from connected_apps a join app_links l on l.connected_app_id = a.id
        order by a.revoked_at is not null, lower(a.name) limit 50
        """;

    /// <summary>The address of Caddy's own pages: its live link, by the id the store knows it by or by its name.</summary>
    public const string CaddySql = """
        select a.origin from connected_apps a left join app_links l on l.connected_app_id = a.id
        where a.revoked_at is null and (l.app_id = 'caddy' or lower(a.name) = 'caddy') order by a.linked_at desc limit 1
        """;

    protected override async ValueTask<Result<DiagnoseView>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var owner = batch.Add(JulOS.Store.StoreErrors.IsOwnerSql, r => r.GetBoolean(0), c.UserId);
        var links = batch.Add(LinksSql, r => new DiagConnection(r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetString(3), r.GetFieldValue<DateTimeOffset>(4), r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5)));
        var config = batch.Add(BackupSettings.ReadSql, BackupSettings.ReadRow);
        var status = batch.Add(BackupStatusStore.ReadSql, BackupStatusStore.Read);
        var recovery = batch.Add(RecoveryStore.StateSql, RecoveryStore.ReadState);
        var setupKey = batch.Add(JulOS.Setup.SetupLink.OriginSql, r => r.GetString(0), JulOS.Setup.StoreSetupKey.Scope);
        var caddy = batch.Add(CaddySql, r => r.GetString(0));
        await batch.RunAsync(c.Ct);
        if (!owner.Items.Single()) return CentreErrors.OwnerOnly;

        var now = clock.GetUtcNow();
        var cfg = BackupSettings.Parse(config.Items);
        var backup = new DiagBackup(cfg.Enabled, cfg.Enabled ? BackupRules.NextRun(now, clock.LocalTimeZone, cfg.Time) : null, status.Items.FirstOrDefault() ?? BackupStatusRow.Empty);
        var (groups, total) = await ErrorStore.NewestAsync(c.Sql, DiagnoseRules.MaxGroups, c.Ct);
        return new DiagnoseView(now, links.Items, backup, [.. groups.Select(g => new DiagErrorGroup(g.AppId, g.AppName, g.Group))], total)
        {
            Silent = about.Silent(),
            KeyOpen = RecoveryStore.Parse(recovery.Items).State != "confirmed",
            CaddySetup = setupKey.Items.Count > 0,
            CaddyOrigin = caddy.Items.FirstOrDefault(),
        };
    }
}

/// <summary>The one error group of the detail page (owner of the centre alone, read only); a group that is not there (cleared, swept) is a 404.</summary>
[NoTool("the diagnose page is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ReadErrorGroup(TimeProvider clock) : Service<ErrorGroupAsk, DiagErrorDetail>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<DiagErrorDetail>> Run(Call<ErrorGroupAsk> c)
    {
        if (!ErrorRules.FingerprintOk(c.In.Fingerprint)) return ErrorFaults.BadFingerprint;
        var batch = c.Sql.Batch();
        var owner = batch.Add(JulOS.Store.StoreErrors.IsOwnerSql, r => r.GetBoolean(0), c.UserId);
        await batch.RunAsync(c.Ct);
        if (!owner.Items.Single()) return CentreErrors.OwnerOnly;
        if (await ErrorStore.OneAsync(c.Sql, c.In.AppId, c.In.Fingerprint, c.Ct) is not { } one) return ErrorFaults.GroupMissing;
        return new DiagErrorDetail(c.In.AppId, one.AppName, one.Group, clock.GetUtcNow());
    }
}

/// <summary>The group a detail page asks for: the app (its link's id) and the group's fingerprint.</summary>
public sealed record ErrorGroupAsk(Guid AppId, string Fingerprint);
