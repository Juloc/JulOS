using System.Collections.Concurrent;
using Base.Core;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Backup;

/// <summary>
/// The page of the backup reads: the settings, what the last runs said (the daily backup, the second target, the restore test), the state of the recovery key and the dumps in the folder with the state of their checksums. The owner of the centre alone (decision 70).
/// ONE trip to the database; the folder is read from the file system. The checksum of a dump is computed once for a file of that size and time and remembered, so a visit does not read every dump again.
/// </summary>
[NoTool("the backup is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ReadBackup(BackupPaths paths) : Service<None, BackupView>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    private readonly ConcurrentDictionary<(string Path, long Bytes, DateTime Changed), string> _checked = new();

    protected override async ValueTask<Result<BackupView>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var owner = batch.Add(JulOS.Store.StoreErrors.IsOwnerSql, r => r.GetBoolean(0), c.UserId);
        var config = batch.Add(BackupSettings.ReadSql, BackupSettings.ReadRow);
        var status = batch.Add(BackupStatusStore.ReadSql, BackupStatusStore.Read);
        var recovery = batch.Add(RecoveryStore.StateSql, RecoveryStore.ReadState);
        await batch.RunAsync(c.Ct);
        if (!owner.Items.Single()) return BackupErrors.OwnerOnly;

        var dumps = new List<DumpView>();
        foreach (var f in BackupFiles.Dumps(paths.Dir))
        {
            var key = (f.Path, f.Bytes, File.GetLastWriteTimeUtc(f.Path));
            if (!_checked.TryGetValue(key, out var state)) _checked[key] = state = await BackupFiles.ChecksumStateAsync(f.Path, c.Ct);
            dumps.Add(new DumpView(f.Name, f.When, f.Bytes, state));
        }
        if (_checked.Count > 500) _checked.Clear();
        var exists = Directory.Exists(paths.Dir);
        return new BackupView(BackupSettings.Parse(config.Items), status.Items.FirstOrDefault() ?? BackupStatusRow.Empty, RecoveryStore.Parse(recovery.Items), dumps, paths.Dir, exists, exists && BackupFiles.Mounted(paths.Dir));
    }
}
