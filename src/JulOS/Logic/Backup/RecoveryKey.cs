using System.Security.Cryptography;
using System.Text;
using Base.Accounts;

namespace JulOS.Backup;

/// <summary>
/// The recovery key (docs/BACKUP.md): 256 random bits that only the owner knows (a password manager). The server never keeps them. With them the secret key of the server (<c>secret.key</c>) is WRAPPED (AES-256-GCM, the key from
/// HKDF-SHA256 of the recovery key): the wrapped file may lie beside the dump, without the recovery key it is worthless. A restore then needs the dump, the wrapped file and the text of the password manager; a new recovery key can be made at any time
/// without sealing anything again. Shown as 52 characters of Base32 in groups of four. Ported from the old JulOS (<c>RecoveryKey</c>), the format of the file is the same.
/// </summary>
public static class RecoveryKey
{
    private const string Header = "JULOS-KEY-WRAP 1";
    private static readonly byte[] Context = Encoding.ASCII.GetBytes("julos-key-wrap-v1");

    public static byte[] New() => RandomNumberGenerator.GetBytes(32);

    /// <summary>Readable: capital letters and digits in groups of four, separated by dashes.</summary>
    public static string Format(byte[] key)
    {
        var text = Base32.Encode(key);
        return string.Join('-', Enumerable.Range(0, (text.Length + 3) / 4).Select(i => text.Substring(i * 4, Math.Min(4, text.Length - i * 4))));
    }

    /// <summary>Reads what a person typed (dashes, spaces and case do not matter). Null when it cannot be a recovery key.</summary>
    public static byte[]? Parse(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > 100) return null;
        try { var key = Base32.Decode(text.Replace("-", "").Replace(" ", "").Trim().ToUpperInvariant()); return key.Length == 32 ? key : null; }
        catch (FormatException) { return null; }
    }

    private static byte[] Derive(byte[] recoveryKey) => HKDF.DeriveKey(HashAlgorithmName.SHA256, recoveryKey, 32, info: Context);

    /// <summary>The wrapped form of the key: nonce (12), tag (16), cipher text.</summary>
    public static byte[] Wrap(byte[] secretKey, byte[] recoveryKey)
    {
        var result = new byte[12 + 16 + secretKey.Length];
        RandomNumberGenerator.Fill(result.AsSpan(0, 12));
        using var aes = new AesGcm(Derive(recoveryKey), 16);
        aes.Encrypt(result.AsSpan(0, 12), secretKey, result.AsSpan(28), result.AsSpan(12, 16), Context);
        return result;
    }

    /// <summary>The key, or null for a wrong recovery key (or a damaged file).</summary>
    public static byte[]? Unwrap(byte[] wrapped, byte[] recoveryKey)
    {
        if (wrapped.Length < 29) return null;
        var plain = new byte[wrapped.Length - 28];
        try
        {
            using var aes = new AesGcm(Derive(recoveryKey), 16);
            aes.Decrypt(wrapped.AsSpan(0, 12), wrapped.AsSpan(28), wrapped.AsSpan(12, 16), plain, Context);
            return plain;
        }
        catch (CryptographicException) { return null; }
    }

    /// <summary>The content of the file beside the dump: a header line and the wrapped bytes as Base64.</summary>
    public static byte[] ToFile(byte[] wrapped) => Encoding.ASCII.GetBytes(Header + "\n" + Convert.ToBase64String(wrapped) + "\n");

    public static byte[]? FromFile(byte[] file)
    {
        var lines = Encoding.ASCII.GetString(file).Split('\n', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
        if (lines.Length != 2 || lines[0] != Header) return null;
        try { return Convert.FromBase64String(lines[1]); }
        catch (FormatException) { return null; }
    }
}
