using System.Security.Cryptography;
using Base.Accounts;
using Base.Core;

namespace JulOS.Links;

/// <summary>
/// The pure rules of the app links and of the install codes (docs/ON-BASE.md step 4; moved from the old <c>AppLinkRules</c> and <c>AppInstallRules</c> where they were pure): the rights JulOS offers, the check of a request's extras, the form of an install code,
/// its life, and what an install may never take over. No database, no network (CODE-03: random values come from <see cref="RandomNumberGenerator"/>).
/// </summary>
public static class LinkRules
{
    /// <summary>The first base that re-links by <c>install.json</c>: an app with an older one is not linked (<see cref="BaseVersions"/>, decision 125).</summary>
    public const string MinBaseVersion = "2.0.1-dev.38";

    // Google: the right "this app may fetch the ONE Google client of JulOS" (decision 144), a STRONG right (StoreRules.IsStrong: it hands out a secret): a code of the store never carries it, the owner gives it with the tap Grant; owner-only at the consent (OwnerOnly).
    // The door is GET /api/apps/v1/google-client (GooglePaths); the client itself is the owner's, entered once at /settings/google.
    public const string Ai = "ai", SignIn = "signin", Tools = "tools", Notify = "notify", Vault = "vault", Hosts = "hosts", Agent = "agent", AiHost = "aihost", Install = "install", Report = "report", Google = "google", Updates = "updates";

    /// <summary>The rights JulOS grants to a connected app, each with the text of the consent page (the texts of JulOS: <c>connect.scope.signin</c> and <c>connect.scope.ai</c>; the other two are the base's).</summary>
    public static IReadOnlyList<ConnectScope> Scopes { get; } =
    [
        ConnectScope.Tools,
        new(SignIn, "connect.scope.signin"),
        ConnectScope.Notify,
        new(Ai, "connect.scope.ai"),
        new(Vault, "connect.scope.vault"),
        new(Hosts, "connect.scope.hosts"),
        new(Agent, "connect.scope.agent"),
        new(AiHost, "connect.scope.aihost"),
        new(Install, "connect.scope.install"),
        new(Report, "connect.scope.report"),
        new(Google, "connect.scope.google"),
        new(Updates, "connect.scope.updates"),
    ];

    /// <summary>
    /// The rights an install code can ask for, in a fixed order. <see cref="Report"/> is a PLAIN right (decision 133): an app may send JulOS its own error reports (<c>POST /api/apps/errors</c>, <c>ErrorPaths</c>), nothing more. It is given at the consent and in every install code
    /// without a tick of its own (the owner's code page and the store's rights add it, <see cref="WithReport"/>), is never owner-only (<see cref="OwnerOnly"/>) and a link without it stays valid: its door answers 401.
    /// </summary>
    public static readonly string[] Offered = [Ai, SignIn, Tools, Notify, Report, Vault, Hosts, Agent, Google, Updates];

    /// <summary>The rights with <see cref="Report"/> added when it is missing (the plain right every code carries, in the place of <see cref="Offered"/>).</summary>
    public static string[] WithReport(IEnumerable<string> rights) => [.. rights.Contains(Report) ? rights : rights.Append(Report)];

    /// <summary>
    /// The right "this app is the AI app of JulOS" (decision 113): only an install code of the store carries it (the owner's own code and a request that is not the store's never do), and only the grant of such an install makes the app THE AI app
    /// (<c>tools.ai_origin</c>) and opens the door of the handover. A grant on the consent page may hold the word, but it makes nothing.
    /// </summary>
    public static readonly string[] StoreOnly = [AiHost];

    /// <summary>
    /// The right "this app may ask JulOS for install codes of other apps" (decision 119): the docker app's own, for its MCP tools. It is in none of <see cref="Offered"/> and <see cref="StoreOnly"/>; it is offered ONLY to the address that is the setting
    /// <c>store.dockerapp_origin</c> (<see cref="InstallAllowed"/>), at the consent page, in a code and in the grant hook, and the door that uses it asks for that address again at every call.
    /// </summary>
    public static bool InstallAllowed(string? origin, string? dockerOrigin) =>
        origin is not null && dockerOrigin is not null && ConnectRules.OriginOf(origin) is { } o && ConnectRules.OriginOf(dockerOrigin) is { } d && string.Equals(o, d, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// The rights only the owner of the centre gives on the consent page (decision 123): the strong ones (<c>agent</c>, <c>hosts</c>, <c>vault</c>, <c>aihost</c>, <c>google</c>, <c>updates</c>; <see cref="JulOS.Store.StoreRules.IsStrong"/>) reach a person's machines and secrets, and <c>ai</c> makes an entry at the AI app. Another
    /// administrator may connect an app and give it every other right. <c>install</c> is the owner's too (decision 166): its key asks for install codes, and a code makes a sign-in client and an AI entry. An install code the owner made and the owner's tap in the store carry these rights as before; they are not a consent.
    /// </summary>
    public static readonly string[] OwnerOnly = [Agent, Hosts, Vault, AiHost, Google, Updates, Ai, Install];

    public static bool IsOwnerOnly(string scope) => OwnerOnly.Contains(scope);

    public const string CodePrefix = "jos_inst_";
    public static readonly TimeSpan CodeLifetime = TimeSpan.FromMinutes(30);

    /// <summary>A used code stays this long, so a replay is recognised.</summary>
    public static readonly TimeSpan CodeRetention = TimeSpan.FromHours(2);

    /// <summary>The most unused codes the owner may have open at the same time (an origin has one: the newer takes the older's place).</summary>
    public const int MaxOpenCodes = 20;

    public static string NewCode() => CodePrefix + Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');

    public static bool CodeShape(string? c) => c is { Length: > 20 and <= 80 } && c.StartsWith(CodePrefix, StringComparison.Ordinal);

    /// <summary>The hash a code is stored by (256 bits of randomness, so a fast hash is enough).</summary>
    public static string Hash(string code) => ConnectRules.Hash(code);

    /// <summary>The wanted rights cut to what is offered, in a fixed order. <paramref name="byStore"/>: the code is the store's, so the rights of <see cref="StoreOnly"/> stay; otherwise they are dropped.</summary>
    /// <param name="origin">The address the code is for. With <paramref name="dockerOrigin"/> (the setting of the store) the right <see cref="Install"/> stays when the two are the same address, and only then.</param>
    public static string[] Cap(IEnumerable<string> want, bool byStore = false, string? origin = null, string? dockerOrigin = null) =>
        [.. (byStore ? [.. Offered, .. StoreOnly] : Offered).Where(want.Contains), .. want.Contains(Install) && InstallAllowed(origin, dockerOrigin) ? new[] { Install } : Array.Empty<string>()];

    /// <summary>
    /// The granter's own check of what a request carries (<see cref="ConnectOptions.CheckExtras"/>, a consent's and an install's alike): a right <c>signin</c> needs the return address and the roles (the base checked their form); without <c>signin</c> the
    /// addresses mean nothing and are not stored. A text for the error page of the consent, or null.
    /// </summary>
    public static string? CheckExtras(IReadOnlyList<string> want, IReadOnlyDictionary<string, string> extras) =>
        want.Contains(SignIn) && !(extras.ContainsKey(ConnectExtra.SigninRedirect.Name) && extras.ContainsKey(ConnectExtra.SigninRoles.Name)) ? "signin needs signin_redirect and signin_roles." : null;

    /// <summary>
    /// The address of JulOS itself or of the AI app: an install can never take these over (the AI app's link holds the right to ask for statements, its address is the owner's to say, JulOS's own is the centre). The one exception is the install of the AI app
    /// itself by the store (<paramref name="aiHost"/>: the request carries <see cref="AiHost"/> and is the store's): its own address is not "own" to it, so it can be installed again at the same address.
    /// </summary>
    public static bool OwnOrigin(string origin, string? issuer, string? aiOrigin, string? siteAddress, bool aiHost = false) =>
        new[] { issuer, aiHost ? null : aiOrigin, siteAddress }.Any(own => own is not null && ConnectRules.OriginOf(own) is { } o && string.Equals(o, origin, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// Checks the form of an install code (every wrong field is named at once, FORM-02) and gives the request cut to what JulOS offers. The origin is an origin and nothing else (https, or http to this machine), the name as an app may give itself, the id the app's own (the
    /// claim <c>app</c> of a chat statement, needed for the right <c>tools</c>), the sign-in addresses on the app's origin, the roles a short list. The back-channel address and the private network are not settable here: the owner sets them afterwards on the page of the app.
    /// </summary>
    public static InstallRequest CleanInstall(InstallCodeInput input, Validator v, bool byStore = false, string? dockerOrigin = null)
    {
        var origin = ConnectRules.OriginOf(input.Origin?.Trim());
        if (origin is null || input.Origin!.Trim().TrimEnd('/') != origin || ConnectRules.UriProblem(origin) is not null || ConnectRules.IssProblem(origin) is not null) { v.Fail("origin", "link.origin"); origin ??= ""; }
        var name = string.IsNullOrWhiteSpace(input.Name) ? null : input.Name.Trim();
        if (name is not null && ConnectRules.NameProblem(name) is not null) v.Fail("name", "link.name");
        var appId = string.IsNullOrWhiteSpace(input.AppId) ? null : input.AppId.Trim();
        if (appId is not null && !ConnectRules.ClientIdOk(appId)) v.Fail("app_id", "link.app_id");
        var scopes = Cap(input.Scopes, byStore, origin, dockerOrigin);
        if (scopes.Length == 0) v.Fail("scopes", "link.scopes");
        if (scopes.Contains(Tools) && appId is null) v.Fail("app_id", "link.app_id_tools");
        if (scopes.Contains(Notify) && !scopes.Contains(SignIn)) v.Fail("scopes", "link.notify_signin");
        string? redirect = null, post = null;
        string[] roles = [];
        if (scopes.Contains(SignIn))
        {
            var (values, problem) = ConnectRules.CheckExtras(ConnectExtra.Signin, n => n switch
            {
                "signin_redirect" => input.SigninRedirect, "signin_post_logout" => input.SigninPostLogout, "signin_roles" => input.SigninRoles, _ => null,
            }, origin);
            if (problem is not null) v.Fail(problem.Split(':')[0] switch { "signin_post_logout" => "signin_post_logout", "signin_roles" => "signin_roles", _ => "signin_redirect" }, "link.address");
            else if (!values.ContainsKey("signin_redirect")) v.Fail("signin_redirect", Validator.Required);
            else if (!values.ContainsKey("signin_roles")) v.Fail("signin_roles", Validator.Required);
            redirect = values.GetValueOrDefault("signin_redirect");
            post = values.GetValueOrDefault("signin_post_logout");
            roles = values.TryGetValue("signin_roles", out var r) ? r.Split(',') : [];
        }
        return new InstallRequest(origin, name, appId, scopes, redirect, post, roles);
    }

    /// <summary>The longest name the AI app takes (its AiRules.MaxNameLength); every name made for it stays within it.</summary>
    public const int MaxEntryName = 60;

    /// <summary>The name an app is entered under: its own, then with the address, then numbered (the names of the centre are unique). None is longer than <see cref="MaxEntryName"/>.</summary>
    public static IEnumerable<string> Names(string name, string origin)
    {
        var host = Uri.TryCreate(origin, UriKind.Absolute, out var u) ? u.Authority : origin;
        var baseName = name.Length > MaxEntryName ? name[..MaxEntryName] : name;
        yield return baseName;
        var withHost = $"{baseName} ({host})";
        yield return withHost.Length > MaxEntryName ? withHost[^MaxEntryName..] : withHost;
        for (var i = 2; i < 20; i++) yield return WithSuffix(name, " " + i);
    }

    /// <summary>The helper name of a renewed entry (the old one still holds the real name): the name cut so that it and " ~" and the token stay within <see cref="MaxEntryName"/>.</summary>
    public static string RenewalName(string name, string token) => WithSuffix(name, " ~" + token);

    private static string WithSuffix(string name, string suffix) => (name.Length + suffix.Length > MaxEntryName ? name[..(MaxEntryName - suffix.Length)] : name) + suffix;
}
