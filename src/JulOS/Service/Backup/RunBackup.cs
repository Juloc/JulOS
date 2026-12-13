using Base.Accounts;
using Base.Core;
using Base.Service;
using JulOS.Hub;
using Npgsql;

namespace JulOS.Backup;

/// <summary>
/// "Back up now": one backup as the daily run does it (the dump, its checksum, the key files, the retention, the second target), also when the daily run is switched off. Execute: the dump and the files are the runner's own work on its own connection, not inside a
/// transaction of the request (like a call to another server, SVC-01). The answer is the name of the dump; a failure is a code with a text, the status table keeps the detail. History: <c>backup.run</c>. The owner of the centre alone.
/// </summary>
[NoTool("the backup is the administration of the owner, not a tool (TOOL-04)")]
public sealed class RunBackup(NpgsqlDataSource db, BackupRunner runner, AuditStore audit) : Service<None, string>
{
    public override ServiceInfo Info => new(Op.Execute, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<string>> Run(Call<None> c)
    {
        if (!await BackupErrors.IsOwnerAsync(db, c.UserId, c.Ct)) return BackupErrors.OwnerOnly;
        var outcome = await runner.RunAsync(c.Ct);
        await audit.AddAsync(c.Caller.Name, "backup.run", c.Client.Address, outcome.Ok ? "ok" : outcome.Code, c.Ct);
        return outcome.Ok ? outcome.File! : BackupErrors.Failed(outcome.Code);
    }
}

/// <summary>Puts the key files right now: the plain copy away or in place as the setting says, <c>secret.key.wrapped</c> beside the dumps when a recovery key is confirmed, in the folder and at the second target. The page calls it after the owner switches the copy or confirms a key, so the folder does not wait for the next run. The owner of the centre alone.</summary>
[NoTool("the backup is the administration of the owner, not a tool (TOOL-04)")]
public sealed class SyncBackupKeys(NpgsqlDataSource db, BackupRunner runner) : Service<None, None>
{
    public override ServiceInfo Info => new(Op.Execute, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        if (!await BackupErrors.IsOwnerAsync(db, c.UserId, c.Ct)) return BackupErrors.OwnerOnly;
        try { await runner.SyncKeyFilesAsync(c.Ct); }
        catch (Exception e) when (e is IOException or UnauthorizedAccessException) { return BackupErrors.Failed("key_files"); }
        return new None();
    }
}
