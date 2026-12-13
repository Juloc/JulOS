using Base.Core;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Backup;

/// <summary>
/// The page of the backup reads: the settings, what the last runs said (the daily backup, the second target, the restore test), the state of the recovery key and the dumps in the folder with the state of their checksums. The owner of the centre alone (decision 70).
/// ONE trip to the database; the folder is read from the file system. A visit never reads a dump itself (PERF-01): the checksum column says <c>recorded</c> (the checksum file beside the dump is there and is one), <c>missing</c> or <c>bad</c>, and <c>ok</c> only for the newest dump
/// that the weekly restore test has read in full after it was made (the test compares it with its checksum first); the full comparison belongs to the run, the copy, the test and the restore.
/// </summary>
[NoTool("the backup is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ReadBackup(BackupPaths paths) : Service<None, BackupView>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<BackupView>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var owner = batch.Add(JulOS.Store.StoreErrors.IsOwnerSql, r => r.GetBoolean(0), c.UserId);
        var config = batch.Add(BackupSettings.ReadSql, BackupSettings.ReadRow);
        var status = batch.Add(BackupStatusStore.ReadSql, BackupStatusStore.Read);
        var recovery = batch.Add(RecoveryStore.StateSql, RecoveryStore.ReadState);
        await batch.RunAsync(c.Ct);
        if (!owner.Items.Single()) return BackupErrors.OwnerOnly;

        var last = status.Items.FirstOrDefault() ?? BackupStatusRow.Empty;
        var dumps = new List<DumpView>();
        foreach (var f in BackupFiles.Dumps(paths.Dir))
        {
            var state = BackupFiles.RecordedState(f.Path);
            if (state == "recorded" && dumps.Count == 0 && last is { RestoreOk: true, RestoreAt: { } tested } && f.When <= tested) state = "ok";          // the newest dump, read by a restore test that came after it
            dumps.Add(new DumpView(f.Name, f.When, f.Bytes, state));
        }
        return new BackupView(BackupSettings.Parse(config.Items), last, RecoveryStore.Parse(recovery.Items), dumps, paths.Dir);
    }
}
