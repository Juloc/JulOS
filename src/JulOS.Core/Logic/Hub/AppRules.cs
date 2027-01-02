using System.Text.RegularExpressions;
using Base.Core;
using Base.Web;

namespace JulOS.Hub;

/// <summary>An app form after the checks: names trimmed, the lists split, the addresses distinct.</summary>
public sealed record CleanApp(string Name, string[] RedirectUris, string[] PostLogoutUris, string? BackchannelUri, string[] Roles, bool BackchannelPrivate);

/// <summary>
/// The checks of the form of an app, in one place and pure (moved from the old <c>OidcAdminEndpoints.Validate</c> and <c>OidcRules</c>): every wrong field is named at once (FORM-02). The rules of the addresses are those of <see cref="IssuerRules"/>;
/// what depends on the address of the centre (the address for the back-channel logout in a development set-up) is checked once more where the issuer is known (<see cref="BackchannelAgainstIssuer"/>).
/// </summary>
public static partial class AppRules
{
    public const int MaxName = 60, MaxAddresses = 10, MaxRoles = 12;

    [GeneratedRegex(@"\s+")] private static partial Regex Blanks();
    [GeneratedRegex(@"[\s,;]+")] private static partial Regex RoleSeparators();

    /// <summary>The addresses of a text: only blanks and line breaks separate them (an address may hold a comma), empty ones fall away, doubles too.</summary>
    public static string[] SplitAddresses(string? text) =>
        [.. Blanks().Split(text ?? "").Where(s => s.Length > 0).Distinct(StringComparer.Ordinal)];

    /// <summary>The role keys of a text: blank, comma or semicolon separate them.</summary>
    public static string[] SplitRoles(string? text) => [.. RoleSeparators().Split(text ?? "").Where(s => s.Length > 0)];

    /// <summary>Checks the whole form; every problem is a field of <paramref name="v"/>. The result is only to be used when <c>v.Ok</c>.</summary>
    public static CleanApp Clean(AppInput input, Validator v)
    {
        var name = v.Text("name", input.Name, MaxName);
        var redirects = SplitAddresses(input.RedirectUris);
        var post = SplitAddresses(input.PostLogoutUris);
        Addresses(v, "redirect_uris", redirects, required: true);
        Addresses(v, "post_logout_uris", post, required: false);
        string? back = null;
        if (!string.IsNullOrWhiteSpace(input.BackchannelUri))
        {
            back = input.BackchannelUri.Trim();
            if (IssuerRules.UriProblem(back) is not null) v.Fail("backchannel_uri", "hub.address");
        }
        else back = FamilyBackchannel(redirects);
        var roles = SplitRoles(input.Roles);
        if (roles.Length is 0 or > MaxRoles || roles.Any(r => !IssuerRules.RoleOk(r)) || roles.Distinct().Count() != roles.Length) v.Fail("roles", "hub.roles");
        return new CleanApp(name, redirects, post, back, roles, input.BackchannelPrivate);
    }

    /// <summary>
    /// The address for logout tokens of an app of the family, from the address of its sign-in (both paths are the base's, <see cref="HubPaths"/>); null for any other app. Without it nobody tells the app that a session ended, and it stays closed for the next
    /// person on a browser with several accounts. The migration 036 says the same for the apps that were here before.
    /// </summary>
    public static string? FamilyBackchannel(IEnumerable<string> redirects) =>
        redirects.FirstOrDefault(r => Uri.TryCreate(r, UriKind.Absolute, out var u) && u.Scheme == Uri.UriSchemeHttps && u.PathAndQuery == HubPaths.Callback && u.Fragment.Length == 0) is { } found
            ? new Uri(new Uri(found), HubPaths.BackChannelLogout).AbsoluteUri : null;

    private static void Addresses(Validator v, string field, string[] list, bool required)
    {
        if (required && list.Length == 0) v.Fail(field, Validator.Required);
        else if (list.Length > MaxAddresses) v.Fail(field, "hub.address_many");
        else if (list.Any(a => IssuerRules.UriProblem(a) is not null)) v.Fail(field, "hub.address");
    }

    /// <summary>The address for the logout token against the address of the centre: http only when the centre itself is on this machine for development, an address of the local network only with the app's tick, never loopback or metadata. True when it is allowed (or there is none).</summary>
    public static bool BackchannelAgainstIssuer(CleanApp app, string? issuer) =>
        app.BackchannelUri is null || IssuerRules.BackchannelProblem(app.BackchannelUri, issuer, app.BackchannelPrivate) is null;
}
