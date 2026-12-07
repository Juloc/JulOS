using Base.Core;

namespace JulOS.Hub;

/// <summary>The one error of a centre that is not set up (no address, or a signing key that cannot be opened): the doors answer it as the protocol wants (503 <c>temporarily_unavailable</c>).</summary>
internal static class Unavailable
{
    public const string Code = "oidc.unavailable";

    public static Error Error => new(ErrorKind.Unavailable, Code, "Signing in through JulOS is not set up.");
}
