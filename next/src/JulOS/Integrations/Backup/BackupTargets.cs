namespace JulOS.Backup;

/// <summary>A file at the second target.</summary>
public sealed record BackupTargetFile(string Name, long Bytes);

/// <summary>
/// The second target, one connection for each comparison (then <c>DisposeAsync</c>). The folder is never created. Every failure is an exception with a message a person can read, without a credential; the caller makes a status of it and the local backup stays valid.
/// Only the folder exists for now (decision 75): a way over the network (SFTP) waits for the owner's decision on its package (CODE-02); the interface is the place it will fit.
/// </summary>
public interface IBackupTarget : IAsyncDisposable
{
    string Description { get; }

    /// <summary>Checks the folder is there and may be written.</summary>
    Task OpenAsync(CancellationToken ct);

    Task<IReadOnlyList<BackupTargetFile>> ListAsync(CancellationToken ct);

    /// <summary>A small file; null when it is not there.</summary>
    Task<byte[]?> ReadAsync(string name, CancellationToken ct);

    /// <summary>A file as a stream (to read an upload back and compare it); null when it is not there. The caller closes it.</summary>
    Task<Stream?> OpenReadAsync(string name, CancellationToken ct);

    /// <summary>Atomic: written under <c>name.tmp</c>, then renamed. An existing file is replaced.</summary>
    Task PutAsync(string name, Stream content, CancellationToken ct);

    Task DeleteAsync(string name, CancellationToken ct);
}

/// <summary>A folder of the file system of the server (a second disk, a mounted network share): files 0600, atomic over <c>.tmp</c>. Ported from the old JulOS.</summary>
public sealed class PathBackupTarget(string dir) : IBackupTarget
{
    public string Description => dir;

    public Task OpenAsync(CancellationToken ct)
    {
        if (BackupFiles.FolderProblem(dir) is { } problem) throw new BackupTargetException(problem == "folder_missing" ? "copy_folder_missing" : "copy_folder_not_writable", dir);
        return Task.CompletedTask;
    }

    public Task<IReadOnlyList<BackupTargetFile>> ListAsync(CancellationToken ct) =>
        Task.FromResult<IReadOnlyList<BackupTargetFile>>([.. Directory.EnumerateFiles(dir).Select(p => new FileInfo(p)).Select(f => new BackupTargetFile(f.Name, f.Length))]);

    public Task<byte[]?> ReadAsync(string name, CancellationToken ct) => Task.FromResult(File.Exists(Path.Combine(dir, name)) ? (byte[]?)File.ReadAllBytes(Path.Combine(dir, name)) : null);

    public Task<Stream?> OpenReadAsync(string name, CancellationToken ct) => Task.FromResult(File.Exists(Path.Combine(dir, name)) ? (Stream?)File.OpenRead(Path.Combine(dir, name)) : null);

    public async Task PutAsync(string name, Stream content, CancellationToken ct)
    {
        var final = Path.Combine(dir, name);
        var tmp = final + ".tmp";
        try
        {
            await using (var fs = BackupFiles.CreatePrivate(tmp))
            {
                await content.CopyToAsync(fs, ct);
                await fs.FlushAsync(ct);
            }
            File.Move(tmp, final, overwrite: true);
        }
        finally { if (File.Exists(tmp)) File.Delete(tmp); }
    }

    public Task DeleteAsync(string name, CancellationToken ct) { File.Delete(Path.Combine(dir, name)); return Task.CompletedTask; }

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}

/// <summary>A failure of the second target with a code (<c>backup.err.&lt;code&gt;</c>) and the detail for the owner.</summary>
public sealed class BackupTargetException(string code, string detail) : Exception(detail)
{
    public string Code { get; } = code;
}
