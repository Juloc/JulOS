using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Backup;

/// <summary>
/// The settings of the backup that are not a danger: the daily run on or off, its time, how many days the dumps stay, and the folder of the second target (empty: none). Every value passes the rule of its setting (OPS-03); the folder must be inside the container,
/// exist and be writable, and be neither the folder of the dumps nor the data folder of the server (it holds the key). A folder that is checked here is checked again at every use. History: <c>backup.settings</c> with the values. The owner of the centre alone.
/// </summary>
[NoTool("the backup is the administration of the owner, not a tool (TOOL-04)")]
public sealed class SaveBackupSettings(AuditStore audit, BackupPaths paths) : Service<BackupSettingsInput, None>
{
    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin);

    protected override Error? Validate(BackupSettingsInput input)
    {
        var v = new Validator();
        if (BackupRules.ParseTime(input.Time?.Trim()) is null) v.Fail("time", "backup.time");
        if (!int.TryParse(input.KeepDays?.Trim(), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var days) || days is < BackupSettings.MinKeepDays or > BackupSettings.MaxKeepDays) v.Fail("keep_days", "backup.keep_days");
        var path = input.CopyPath?.Trim();
        if (!string.IsNullOrEmpty(path) && BackupRules.CopyPathProblem(path, paths.Dir, paths.DataDir) is { } problem) v.Fail("copy_path", "backup." + problem);
        return v.Error;
    }

    protected override async ValueTask<Result<None>> Run(Call<BackupSettingsInput> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return BackupErrors.OwnerOnly;
        var path = c.In.CopyPath?.Trim().TrimEnd('/');
        // the folder is looked at only now, for the owner alone (a probe file is written into it)
        if (!string.IsNullOrEmpty(path) && BackupFiles.FolderProblem(path) is { } missing) return BackupErrors.Field("copy_path", missing == "folder_missing" ? "copy_folder_missing" : "copy_folder_not_writable");
        var time = BackupRules.ParseTime(c.In.Time!.Trim())!.Value;
        var days = int.Parse(c.In.KeepDays!.Trim(), System.Globalization.CultureInfo.InvariantCulture);
        await Put(c.Tx, BackupSettings.EnabledKey, c.In.Enabled ? "true" : "false", c.Ct);
        await Put(c.Tx, BackupSettings.TimeKey, System.Text.Json.JsonSerializer.Serialize(BackupRules.FormatTime(time)), c.Ct);
        await Put(c.Tx, BackupSettings.KeepDaysKey, days.ToString(System.Globalization.CultureInfo.InvariantCulture), c.Ct);
        if (string.IsNullOrEmpty(path)) await c.Tx.ExecAsync("delete from instance_settings where key = $1", c.Ct, BackupSettings.CopyPathKey);
        else await Put(c.Tx, BackupSettings.CopyPathKey, System.Text.Json.JsonSerializer.Serialize(path), c.Ct);
        await audit.AddAsync(c.Tx, c.Caller.Name, "backup.settings", c.Client.Address, $"enabled: {(c.In.Enabled ? "yes" : "no")}, time: {BackupRules.FormatTime(time)}, keep days: {days}, second target: {(string.IsNullOrEmpty(path) ? "-" : path)}", c.Ct);
        return new None();
    }

    internal static async Task Put(SqlTx tx, string key, string json, CancellationToken ct)
    {
        var stored = BackupSettings.Normalize(key, json) ?? throw new InvalidOperationException($"The rule of '{key}' refuses its own value.");
        await tx.ExecAsync("insert into instance_settings (key, value) values ($1, $2::jsonb) on conflict (key) do update set value = excluded.value, updated_at = now()", ct, key, stored);
    }
}

/// <summary>
/// Switches the plain copy of the secret key beside every dump (and at the second target) on or off. ON is WEAK: whoever gets the folder gets the key to every sealed value (the passwords, the sign-in secrets, the vault); the page says so. A dangerous step (AUTH-15: the proof is
/// asked for). Off takes the plain copies away at once (<see cref="SyncBackupKeys"/> does it after this call). History: <c>backup.keycopy</c>.
/// </summary>
[NoTool("the backup is the administration of the owner, not a tool (TOOL-04)")]
public sealed class SetKeyCopy(AuditStore audit) : Service<KeyCopyInput, None>
{
    public const string Purpose = "backup.keycopy";

    public override ServiceInfo Info => new(Op.Write, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    protected override async ValueTask<Result<None>> Run(Call<KeyCopyInput> c)
    {
        if (!await AppRegistry.IsOwnerAsync(c.Tx, c.UserId, c.Ct)) return BackupErrors.OwnerOnly;
        await SaveBackupSettings.Put(c.Tx, BackupSettings.KeyCopyKey, c.In.On ? "true" : "false", c.Ct);
        await audit.AddAsync(c.Tx, c.Caller.Name, "backup.keycopy", c.Client.Address, c.In.On ? "on" : "off", c.Ct);
        return new None();
    }
}
