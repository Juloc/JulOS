using Base.Accounts;
using Base.Core;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Backup;

/// <summary>
/// Makes a recovery key (docs/BACKUP.md) and gives it back ONCE, as the text of the password manager: 52 characters in groups of four. The server keeps only the secret key of the server WRAPPED with it, and as PENDING: it counts only after
/// <see cref="ConfirmRecoveryKey"/>, so the old key (when there is one) stays valid until the person has saved the new one. A dangerous step (AUTH-15). History: <c>backup.recovery.new</c>, never the key. The owner of the centre alone.
/// </summary>
[NoTool("the backup is the administration of the owner, and its answer is a secret (TOOL-04)")]
public sealed class NewRecoveryKey(AuditStore audit, BackupKey secretKey, TimeProvider clock) : Service<None, RecoveryKeyShown>
{
    public const string Purpose = "backup.recovery";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose, Secret = true };

    protected override async ValueTask<Result<RecoveryKeyShown>> Run(Call<None> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return BackupErrors.OwnerOnly;
        byte[] key;
        try { key = secretKey.Bytes(); }
        catch (FormatException) { return BackupErrors.NoSecretKey; }
        var recovery = RecoveryKey.New();
        var now = clock.GetUtcNow();
        await RecoveryStore.SetPendingAsync(c.Tx, RecoveryKey.Wrap(key, recovery), now, c.Ct);
        await audit.AddAsync(c.Tx, c.Caller.Name, "backup.recovery.new", c.Client.Address, null, c.Ct);
        return new RecoveryKeyShown(RecoveryKey.Format(recovery), now);
    }
}

/// <summary>"I have saved it": the waiting recovery key counts from now on and every backup puts <c>secret.key.wrapped</c> beside the dump (the page then calls <see cref="SyncBackupKeys"/>, so the file is there before the next run). A dangerous step (AUTH-15). History: <c>backup.recovery.confirm</c>.</summary>
[NoTool("the backup is the administration of the owner, not a tool (TOOL-04)")]
public sealed class ConfirmRecoveryKey(AuditStore audit, TimeProvider clock) : Service<None, None>
{
    public const string Purpose = "backup.recovery_confirm";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return BackupErrors.OwnerOnly;
        if (!await RecoveryStore.ConfirmAsync(c.Tx, clock.GetUtcNow(), c.Ct)) return BackupErrors.NoPending;
        await audit.AddAsync(c.Tx, c.Caller.Name, "backup.recovery.confirm", c.Client.Address, null, c.Ct);
        return new None();
    }
}
