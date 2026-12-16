using System.IO.Compression;
using System.IO.Pipelines;
using System.Security.Cryptography;
using System.Text;
using Base.Web.Backup;
using Npgsql;

namespace JulOS.Backup;

/// <summary>
/// The file of a dump (docs/BACKUP.md, decision 134). NEW files are written ONLY through the base's <see cref="EncryptedStream"/> (RFC 8188, aes128gcm, the master key is the secret key of the server): the file is the encryption of the gzip of the dump text,
/// so what the restore reads after the decryption is the very format the old files had. READING chooses by the header of the file, never by its name: the header of RFC 8188 (a salt of 16 bytes, the record size 65536, an empty key id), else gzip, else text that is unpacked already.
/// No cryptography of its own is here; the only crypto is the base's.
/// <para>
/// <b>OLD FORMAT, read-only (<see cref="OpenOld"/>, <see cref="Form.Gzip"/>, <see cref="Form.Text"/>).</b> Before decision 134 JulOS wrote the gzip dump with no encryption of the file (the sealed values inside were sealed with the secret key, as they are now). Such files lie in the backup
/// folder and at the second target until the retention takes them away. The old format is NEVER written again. That reading is deleted in a later slice, once no old file can be left (the retention window plus the newest three, see docs/BACKUP.md).
/// </para>
/// </summary>
public static class DumpFile
{
    public enum Form { Encrypted, Gzip, Text }

    /// <summary>The header of an RFC 8188 file of the base: 16 bytes of salt, then the record size (4 bytes, big endian, 65536) and the length of the key id (0).</summary>
    private static readonly byte[] HeaderTail = [0x00, 0x01, 0x00, 0x00, 0x00];
    private const int SaltSize = 16;

    /// <summary>What a file is, by its first bytes.</summary>
    public static Form Sniff(ReadOnlySpan<byte> head)
    {
        if (head.Length >= SaltSize + HeaderTail.Length && head.Slice(SaltSize, HeaderTail.Length).SequenceEqual(HeaderTail)) return Form.Encrypted;
        return head.Length >= 2 && head[0] == 0x1f && head[1] == 0x8b ? Form.Gzip : Form.Text;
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
    /// so nothing of the dump lies on the disk in plain form. The master key is the 32 bytes of the secret key. A failure of the dump or of the output ends both and is thrown.
    /// </summary>
    public static async Task<DumpSummary> WriteAsync(NpgsqlDataSource db, Stream output, byte[] masterKey, DateTimeOffset now, CancellationToken ct)
    {
        var pipe = new Pipe();
        var encrypt = Task.Run(async () =>
        {
            try { await EncryptedStream.EncryptAsync(pipe.Reader.AsStream(), output, masterKey, ct); await pipe.Reader.CompleteAsync(); }
            catch (Exception e) { await pipe.Reader.CompleteAsync(e); throw; }
        }, CancellationToken.None);
        DumpSummary summary;
        try
        {
            await using (var gz = new GZipStream(pipe.Writer.AsStream(leaveOpen: true), CompressionLevel.Optimal))
            await using (var text = new StreamWriter(gz, new UTF8Encoding(false)) { NewLine = "\n" })
                summary = await DbDump.WriteAsync(db, text, now, ct: ct);
        }
        catch (Exception e)
        {
            await pipe.Writer.CompleteAsync(e);
            try { await encrypt; } catch (Exception) { /* the fault of the dump is the one to report */ }
            throw;
        }
        await pipe.Writer.CompleteAsync();
        await encrypt;
        return summary;
    }

    /// <summary>A dump opened to be read: its text, and the plain copy of an encrypted file (deleted with it).</summary>
    public sealed class Opened(StreamReader reader, string? plainCopy) : IDisposable
    {
        public StreamReader Reader => reader;

        public void Dispose()
        {
            reader.Dispose();
            if (plainCopy is not null) try { File.Delete(plainCopy); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { /* a leftover has our name and goes with the next run */ }
        }
    }

    /// <summary>
    /// Opens a dump for reading, by its header. An encrypted file is opened with <paramref name="masterKey"/> (the secret key that is to apply) into a private plain copy in <paramref name="tempDir"/> (the base's <see cref="EncryptedStream.DecryptToFileAsync"/>: renamed only after every
    /// record checked), which is deleted with the result. A failure of the file is a <see cref="BackupException"/> with a code of JulOS (<c>file_key</c>: no record opens, so a wrong key or a damaged file; <c>cut_off</c>; <c>not_a_dump</c>).
    /// </summary>
    public static async Task<Opened> OpenAsync(string path, byte[] masterKey, string tempDir, CancellationToken ct = default)
    {
        if (Sniff(path) != Form.Encrypted) return OpenOld(path);
        var plain = Path.Combine(tempDir, BackupRules.RestoreTempPrefix + Convert.ToHexStringLower(RandomNumberGenerator.GetBytes(8)));
        try
        {
            await using (var encrypted = File.OpenRead(path)) await EncryptedStream.DecryptToFileAsync(encrypted, plain, masterKey, ct);
            return new Opened(Gzip(File.OpenRead(plain)), plain);
        }
        catch (BackupException e) when (e.Code is BackupException.Corrupt or BackupException.Truncated or BackupException.Format)
        {
            throw new BackupException(e.Code switch { BackupException.Corrupt => "file_key", BackupException.Truncated => "cut_off", _ => "not_a_dump" }, e.Message);
        }
        catch
        {
            try { File.Delete(plain); } catch (Exception e) when (e is IOException or UnauthorizedAccessException) { }
            throw;
        }
    }

    /// <summary>OLD FORMAT, read-only (decision 134): a gzip dump, or text that is unpacked already. Needs no key; delete it with the old files (see the class).</summary>
    public static Opened OpenOld(string path)
    {
        var fs = File.OpenRead(path);
        var b1 = fs.ReadByte();
        var b2 = fs.ReadByte();
        fs.Position = 0;
        return new Opened(b1 == 0x1f && b2 == 0x8b ? Gzip(fs) : new StreamReader(fs, new UTF8Encoding(false)), null);
    }

    private static StreamReader Gzip(Stream s) => new(new GZipStream(s, CompressionMode.Decompress), new UTF8Encoding(false));
}
