using System.IO.Compression;
using System.Text;
using JulOS.Backup;

namespace JulOS.Tests.Backup;

/// <summary>
/// What the OLD backup code of JulOS wrote (before decision 134). Only what truly needs the old code is a committed file: <c>old-secret.key.wrapped</c> (the secret key of the test host wrapped by the old code) with the made-up recovery key that opens it
/// (<c>old-recovery-key.txt</c>); the layout is the old one: the first line <c>JULOS-KEY-WRAP 1</c>, then the Base64 of nonce (12 bytes), tag (16) and the cipher text of the 32-byte key (AES-256-GCM, HKDF-SHA256 of the recovery key with the info <c>julos-key-wrap-v1</c>, which is also the associated data).
/// The old DUMP was a plain gzip of the dump text; it is made here at run time the way the old writer made it (the dump of the made-up install through a <see cref="GZipStream"/>), and the secret key is the test constant. Nothing in these files is real (SEC-06).
/// </summary>
internal static class Fixtures
{
    public static string Path(string name) => System.IO.Path.Combine(AppContext.BaseDirectory, "Backup", "fixtures", name);

    public static string Text(string name) => File.ReadAllText(Path(name)).Trim();

    public static byte[] Bytes(string name) => File.ReadAllBytes(Path(name));

    public const string OldRecoveryKey = "old-recovery-key.txt", OldWrapped = "old-secret.key.wrapped";

    /// <summary>The secret key the old wrapped file holds: the test constant of the test host (the wrapped fixture was made from it).</summary>
    public static string SecretKey => AppKit.Key;

    /// <summary>The file a person gives with <c>--key</c>: the key as text.</summary>
    public static string WriteSecretKeyFile(string folder)
    {
        var path = System.IO.Path.Combine(folder, "old-secret.key");
        File.WriteAllText(path, SecretKey + "\n");
        return path;
    }

    /// <summary>An OLD-format dump of the made-up install of <paramref name="h"/>: a plain gzip of the dump text, as the old writer made it.</summary>
    public static async Task MakeOldDumpAsync(BackupHost h, string path)
    {
        await using var fs = File.Create(path);
        await using var gz = new GZipStream(fs, CompressionLevel.Optimal);
        await using var text = new StreamWriter(gz, new UTF8Encoding(false)) { NewLine = "\n" };
        await DbDump.WriteAsync(h.Data, text, DateTimeOffset.UtcNow);
    }
}
