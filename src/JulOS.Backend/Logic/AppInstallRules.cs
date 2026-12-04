using System.Security.Cryptography;

namespace JulOS.Backend.Logic;

/// <summary>What the Docker app asks for when it installs an app (stored with the install code, docs/SCOPE-HUB.md "5.2 install link"). Want is already cut to the cap.</summary>
public sealed record InstallGrant(string Name, string Origin, string Return, string[] Want, string? SigninRedirect, string? SigninPostLogout, string? SigninBackchannel, string[]? SigninRoles, bool PrivateNetwork, bool Replace = false);

/// <summary>Pure rules of the install link: the code, its life, the scope cap.</summary>
public static class AppInstallRules
{
    public const string CodePrefix = "jos_inst_";
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(30);
    /// <summary>Used rows stay a while so a replay is recognised.</summary>
    public static readonly TimeSpan CodeRetention = TimeSpan.FromHours(2);
    public const string IssueScope = "apps.install";

    /// <summary>The scopes an install grant can ever hold. apps.install and statements are never among them; bindings has no way yet.</summary>
    public static readonly string[] Offered = ["ai", "signin", "tools", "notify"];

    public static string NewCode() => CodePrefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static bool CodeShape(string? c) => c is { Length: > 20 and <= 80 } && c.StartsWith(CodePrefix, StringComparison.Ordinal);

    /// <summary>The wanted scopes cut to what is offered, in a fixed order.</summary>
    public static string[] Cap(IEnumerable<string> want) => [.. Offered.Where(want.Contains)];
}
