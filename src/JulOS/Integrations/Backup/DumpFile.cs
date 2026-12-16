using System.IO.Compression;
using System.IO.Pipelines;
using System.Runtime.ExceptionServices;
using System.Text;
using Base.Web.Backup;
using Npgsql;

namespace JulOS.Backup;

/// <summary>
/// The file of a dump (docs/BACKUP.md, decision 134). NEW files are written ONLY through the base's <see cref="EncryptedStream"/> (RFC 8188, aes128gcm, the master key is the secret key of the server): the file is the encryption of the gzip of the dump text,
/// so what the restore reads after the decryption is the very format the old files had. READING chooses by the header of the file, never by its name: a file that starts with the gzip magic (and is not an RFC 8188 header) is OLD; everything else goes the encrypted way,
/// so a short or damaged encrypted file ends in <c>cut_off</c> or <c>file_key</c> and never as text. No cryptography of its own is here; the only crypto is the base's.
/// <para>
/// <b>OLD FORMAT, read-only (<see cref="OpenOld"/>, <see cref="Form.Gzip"/>).</b> Before decision 134 JulOS wrote the gzip dump with no encryption of the file (the sealed values inside were sealed with the secret key, as they are now). Such files lie in the backup
/// folder and at the second target until the retention takes them away. The old format is NEVER written again. That reading is deleted in a later slice, once no old file can be left (the retention window plus the newest three, see docs/BACKUP.md).
/// </para>
/// </summary>
public static class DumpFile
{
    public enum Form { Encrypted, Gzip }

    /// <summary>The end of the header of an RFC 8188 file of the base after its 16 bytes of salt: the record size (4 bytes, big endian, 65536) and the length of the key id (0).</summary>
    private static readonly byte[] HeaderTail = [0x00, 0x01, 0x00, 0x00, 0x00];
    private const int SaltSize = 16;

    /// <summary>
    /// What a file is, by its first bytes: OLD when it starts with the gzip magic <c>1f 8b</c>, else encrypted. The one exception is a salt that happens to begin with those two bytes (one file in 65536): the RFC 8188 header after the salt shows it is ours.
    /// </summary>
    public static Form Sniff(ReadOnlySpan<byte> head)
    {
        if (head.Length < 2 || head[0] != 0x1f || head[1] != 0x8b) return Form.Encrypted;
        return head.Length >= SaltSize + HeaderTail.Length && head.Slice(SaltSize, HeaderTail.Length).SequenceEqual(HeaderTail) ? Form.Encrypted : Form.Gzip;
    }

    public static Form Sniff(string path)
    {
        using var fs = File.OpenRead(path);
        var head = new byte[SaltSize + HeaderTail.Length];
        var n = fs.ReadAtLeast(head, head.Length, throwOnEndOfStream: false);
        return Sniff(head.AsSpan(0, n));
    }

    /// <summary>
    /// Writes the dump of the database as a new file of the base's encrypted format: the text goes through gzip into a pipe, and <see cref="EncryptedStream.EncryptAsync(Stream, Stream, ReadOnlyMemory{byte}, CancellationToken)"/> reads the other end into <paramref name="output"/>,
    /// so nothing of the dump lies on the disk in plain form. The master key is the 32 bytes of the secret key. A fault of the output ends the dump at once (a linked token) and is the one thrown; a fault of the dump ends the encryption.
    /// </summary>
    public static async Task<DumpSummary> WriteAsync(NpgsqlDataSource db, Stream output, byte[] masterKey, DateTimeOffset now, CancellationToken ct)
    {
        using var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pipe = new Pipe();
        var encrypt = Task.Run(async () =>
        {
            try { await EncryptedStream.EncryptAsync(pipe.Reader.AsStream(), output, masterKey, stop.Token); await pipe.Reader.CompleteAsync(); }
            catch (Exception e) { stop.Cancel(); await pipe.Reader.CompleteAsync(e); throw; }          // the dump has no reason to go on
        }, CancellationToken.None);
        DumpSummary summary;
        try
        {
            await using (var gz = new GZipStream(pipe.Writer.AsStream(leaveOpen: true), CompressionLevel.Optimal))
            await using (var text = new StreamWriter(gz, new UTF8Encoding(false)) { NewLine = "\n" })
                summary = await DbDump.WriteAsync(db, text, now, ct: stop.Token);
        }
        catch (Exception e)
        {
            await pipe.Writer.CompleteAsync(e);
            Exception? fault = null;
            try { await encrypt; } catch (Exception f) { fault = f; }
            if (fault is not null and not OperationCanceledException) ExceptionDispatchInfo.Capture(fault).Throw();          // the output failed: that is the cause, the dump was only cancelled
            throw;
        }
        await pipe.Writer.CompleteAsync();
        await encrypt;
        return summary;
    }

    /// <summary>
    /// A dump opened to be read: its text, and for an encrypted file the decryption that feeds it. <b>The text may end before the decryption has checked its last record</b> (a record added after the end, a changed tag): whoever restores calls
    /// <see cref="VerifiedAsync"/> before it commits anything. Disposing stops the decryption.
    /// </summary>
    public sealed class Opened(StreamReader reader, Task verified, CancellationTokenSource? stop) : IAsyncDisposable
    {
        public StreamReader Reader => reader;

        /// <summary>Completes when the whole file was read and every record checked; throws the fault (<see cref="BackupException"/> with <c>file_key</c>, <c>cut_off</c> or <c>not_a_dump</c>) otherwise. An old file has nothing to check.</summary>
        public Task VerifiedAsync() => verified;

        public async ValueTask DisposeAsync()
        {
            stop?.Cancel();
            reader.Dispose();
            try { await verified; } catch (Exception) { /* a fault was reported to the reader already */ }
            stop?.Dispose();
        }
    }

    /// <summary>
    /// Opens a dump for reading, by its header. An encrypted file is decrypted as a STREAM by the base's <see cref="EncryptedStream.DecryptAsync"/> into a pipe that the gzip reader reads: no plain copy of the dump ever lies on the disk. A fault of the file reaches the
    /// reader as a <see cref="BackupException"/> with a code of JulOS: <c>file_key</c> (a record does not open: a wrong key or a damaged file), <c>cut_off</c>, <c>not_a_dump</c>. The text of such a fault never holds bytes of the file.
    /// </summary>
    public static Task<Opened> OpenAsync(string path, byte[] masterKey, CancellationToken ct = default)
    {
        if (Sniff(path) == Form.Gzip) return Task.FromResult(OpenOld(path));
        var stop = CancellationTokenSource.CreateLinkedTokenSource(ct);
        var pipe = new Pipe();
        var verified = Task.Run(async () =>
        {
            try
            {
                await using var encrypted = File.OpenRead(path);
                await EncryptedStream.DecryptAsync(encrypted, pipe.Writer.AsStream(leaveOpen: true), masterKey, stop.Token);
                await pipe.Writer.CompleteAsync();
            }
            catch (Exception e)
            {
                var fault = Mapped(e);
                await pipe.Writer.CompleteAsync(fault);
                throw fault;
            }
        }, CancellationToken.None);
        return Task.FromResult(new Opened(Gzip(pipe.Reader.AsStream()), verified, stop));
    }

    private static Exception Mapped(Exception e) => e is BackupException b
        ? b.Code switch
        {
            BackupException.Corrupt => new BackupException("file_key", "The dump does not open with the key (a wrong key, or the file is damaged)."),
            BackupException.Truncated => new BackupException("cut_off", "The dump file is cut off."),
            BackupException.Format => new BackupException("not_a_dump", "This is not a dump file of JulOS."),
            _ => b,
        }
        : e;

    /// <summary>OLD FORMAT, read-only (decision 134): a gzip dump. Needs no key; delete it with the old files (see the class).</summary>
    public static Opened OpenOld(string path) => new(Gzip(File.OpenRead(path)), Task.CompletedTask, null);

    private static StreamReader Gzip(Stream s) => new(new GZipStream(s, CompressionMode.Decompress), new UTF8Encoding(false));
}
