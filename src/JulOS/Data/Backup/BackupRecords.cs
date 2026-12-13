namespace JulOS.Backup;

// The records of the backup (docs/BACKUP.md, step 9a). Nothing here holds the recovery key; the secret key of the server lives only in <see cref="BackupKey"/>, which never prints it.

/// <summary>
/// Where the backup lives: <see cref="Dir"/> the folder of the dumps (<c>backup</c> inside the data folder, so inside the volume <c>data</c>: OPS-01 allows no other; the server makes it, private) and <see cref="DataDir"/> the data folder of the server (the base's <c>BASE_DATA</c>, where
/// <c>secret.key</c> lives). A test registers its own before the host (<c>TryAddSingleton</c>), so no new setting from outside exists (OPS-03).
/// </summary>
public sealed record BackupPaths(string Dir, string DataDir)
{
    /// <summary>The paths for a data folder: the dumps go to <c>backup</c> inside it.</summary>
    public static BackupPaths For(string dataDir) => new(Path.Combine(dataDir, "backup"), dataDir);
}

/// <summary>The connection of the server again (the base's <c>BASE_DB</c> and <c>BASE_DB_PASSWORD_FILE</c>): the weekly restore test opens a second data source with it whose search path is the throw-away schema.</summary>
public sealed record BackupDatabase(string Connection, string? PasswordFile);

/// <summary>
/// The secret key of the server as the base resolved it (the file <c>secret.key</c> of the data folder, or the test value): needed to wrap it with the recovery key and to copy it. It never prints, never goes into a log or an answer.
/// </summary>
public sealed class BackupKey(string base64)
{
    public string Text { get; } = base64.Trim();

    /// <summary>The 32 bytes of the key.</summary>
    public byte[] Bytes() => Convert.FromBase64String(Text);

    public override string ToString() => "BackupKey";
}

/// <summary>What the settings of the backup say (<see cref="BackupSettings"/>): a value that is not valid is its default.</summary>
public sealed record BackupConfig(bool Enabled, TimeOnly Time, int KeepDays, string? CopyPath, bool KeyCopy)
{
    public const int DefaultKeepDays = 14;
    public static readonly TimeOnly DefaultTime = new(3, 0);
    public static readonly BackupConfig Default = new(true, DefaultTime, DefaultKeepDays, null, false);
}

/// <summary>A dump in the folder: its path, the time its name says, its size.</summary>
public sealed record BackupFile(string Path, DateTimeOffset When, long Bytes)
{
    public string Name => System.IO.Path.GetFileName(Path);
}

/// <summary>What is in the status table. A state is <c>null</c> when it never ran.</summary>
public sealed record BackupStatusRow(
    DateTimeOffset? LastAt, string? LastFile, long? LastBytes, string? LastSha256, bool? LastOk, string? LastError, string? LastDetail,
    DateTimeOffset? CopyAt, string? CopyTarget, bool? CopyOk, string? CopyError, string? CopyDetail,
    DateTimeOffset? RestoreAt, bool? RestoreOk, long? RestoreRows, string? RestoreError, string? RestoreDetail)
{
    public static readonly BackupStatusRow Empty = new(null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null, null);
}

/// <summary>The recovery key as the page needs it: none, pending (made, not yet confirmed; a confirmed one may still stand beside it) or confirmed.</summary>
public sealed record RecoveryState(string State, DateTimeOffset? CreatedAt, DateTimeOffset? ConfirmedAt, bool Replacing);

/// <summary>The result of a backup run: the failure is a code with a text (<c>backup.err.&lt;code&gt;</c>), never an exception.</summary>
public sealed record BackupOutcome(bool Ok, string? File, long Bytes, string? Code, string? Detail)
{
    public static BackupOutcome Done(string file, long bytes) => new(true, file, bytes, null, null);
    public static BackupOutcome Failed(string code, string? detail = null) => new(false, null, 0, code, detail);

    /// <summary>The dump is written and recorded, only the key files beside it could not be (<c>key_files</c>): a failure to tell the owner of, but no reason for another dump (<see cref="DumpWritten"/>).</summary>
    public static BackupOutcome KeyFilesFailed(string file, long bytes, string? detail) => new(false, file, bytes, "key_files", detail);

    /// <summary>A dump exists from this run, whatever else failed.</summary>
    public bool DumpWritten => File is not null;
}

/// <summary>A dump as the page lists it. <see cref="Checksum"/>: <c>ok</c> (read in full by the weekly restore test after it was made), <c>recorded</c> (a checksum file beside it, the dump not read now), <c>missing</c> (no .sha256 beside it) or <c>bad</c> (the checksum file is none).</summary>
public sealed record DumpView(string Name, DateTimeOffset When, long Bytes, string Checksum);

/// <summary>Everything the page of the backup shows.</summary>
public sealed record BackupView(BackupConfig Config, BackupStatusRow Status, RecoveryState Recovery, IReadOnlyList<DumpView> Dumps, string Dir);

/// <summary>The input of the settings form: the texts as the person typed them.</summary>
public sealed record BackupSettingsInput(bool Enabled, string? Time, string? KeepDays, string? CopyPath);

/// <summary>What the settings save leaves to do after it: the second target the owner left (changed or cleared), where a plain copy of the key may lie; null when the target did not change (<see cref="BackupRunner.ForgetKeyAtAsync"/>).</summary>
public sealed record BackupSaved(string? LeftTarget);

/// <summary>The second target that was left, as the page got it from <see cref="BackupSaved"/>.</summary>
public sealed record ForgetInput(string? Target);

/// <summary>The switch of the plain copy of the key.</summary>
public sealed record KeyCopyInput(bool On);

/// <summary>"I have saved it": names the pending key the person was shown by its moment (<see cref="RecoveryStore.Token"/>), so a newer key is never confirmed in its place.</summary>
public sealed record ConfirmKeyInput(string? Pending);

/// <summary>A new recovery key as it is shown ONCE: the text in groups of four.</summary>
public sealed record RecoveryKeyShown(string Text, DateTimeOffset CreatedAt);
