using System.Security.Cryptography;
using System.Text;
using Base.Accounts;

namespace JulOS.Hosts;

/// <summary>
/// The enrolment code and the token of an agent (moved from the old JulOS, same forms: an installed agent keeps its token, and an installer asks for the same code shape). The code is short (50 bits, <c>XXXXX-XXXXX</c>), used once and valid for minutes only; it is exchanged for a token
/// (256 bits of randomness, prefix <c>jat_</c>). Only the SHA-256 value of either is stored.
/// </summary>
public static class AgentCredentials
{
    public const string TokenPrefix = "jat_";
    public const int CodeLength = 10;
    public const int MaxTokenLength = 80;

    /// <summary>The roles an agent can be enrolled for (<see cref="AgentRoute"/>): a code is made for one of them and the token it gives belongs to that role at that machine.</summary>
    public static bool IsRole(string? role) => AgentRoute.IsRole(role);

    public static string NewCode()
    {
        var raw = Base32.Encode(RandomNumberGenerator.GetBytes(7))[..CodeLength];
        return raw[..5] + "-" + raw[5..];
    }

    public static string NormalizeCode(string? input) => new((input ?? "").Where(c => c is not ('-' or ' ')).Select(char.ToUpperInvariant).ToArray());

    public static bool LooksLikeCode(string? input) => NormalizeCode(input) is { Length: CodeLength } n && n.All(c => c is >= 'A' and <= 'Z' or >= '2' and <= '7');

    public static string HashCode(string code) => Sha256(NormalizeCode(code));

    public static string NewToken() => TokenPrefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static string HashToken(string token) => Sha256(token);

    /// <summary>The token of a <c>Bearer</c> header, or "" when the header is not one.</summary>
    public static string FromHeader(string? header) => header is not null && header.StartsWith("Bearer ", StringComparison.Ordinal) ? header["Bearer ".Length..].Trim() : "";

    private static string Sha256(string s) => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(s)));
}
