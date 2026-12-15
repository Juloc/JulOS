using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Web;
using JulOS.Links;

namespace JulOS.Store;

/// <summary>
/// The pure rules of the store (decisions 37 to 40): the form of an app id and of an address, what an install of the store asks of the link (the code), and which outcomes of a job of the docker app are a success. No database, no network.
/// </summary>
public static partial class StoreRules
{
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,59}$")] private static partial Regex AppShape();
    [GeneratedRegex("^[a-z][a-z0-9-]{0,31}$")] private static partial Regex SymbolShape();
    [GeneratedRegex("^(?=.{1,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\\.)+[a-z]{2,63}$")] private static partial Regex HostShape();

    public const string Home = "home", Internet = "internet";

    public static bool AppOk(string? app) => app is not null && AppShape().IsMatch(app);

    /// <summary>The form of a symbol the docker app names: a kit icon name (the sprite may not know it, the page then falls back to the first letter).</summary>
    public static bool SymbolOk(string? symbol) => symbol is not null && SymbolShape().IsMatch(symbol);

    /// <summary>A full host name, lower case: at least two labels, no port, no path (the docker app makes the route for exactly this name).</summary>
    public static bool HostOk(string? host) => host is not null && HostShape().IsMatch(host);

    public static bool ReachOk(string? reach) => reach is Home or Internet;

    /// <summary>The origin an app of this host is reached at, and the one its install code is made for.</summary>
    public static string OriginOf(string host) => "https://" + host;

    /// <summary>The words the owner sees for the end of a job: the codes of its outcome that mean the app is running.</summary>
    public static bool Succeeded(string? outcome) => outcome is "ok" or "ok_no_address" or "ok_address_pending" or "address_failed";

    /// <summary>The catalog id of the AI app (decision 113): its install by the store makes it THE AI app of JulOS.</summary>
    public const string AiApp = "ai";

    /// <summary>Whether an install of this app carries the right <see cref="LinkRules.AiHost"/> (only the AI app does).</summary>
    public static bool IsAiApp(string app) => app == AiApp;

    /// <summary>
    /// The rights an install of the store gives: sign-in, the tools of the AI app and the notices; the AI only when the AI app is connected (the install code asks for an entry there, which fails otherwise). The AI app itself gets <c>aihost</c> instead of <c>ai</c>
    /// (decision 113: it is the AI app, so it gets no entry at itself, and the right makes it THE AI app and lets it hand JulOS its key). The sign-in addresses are those every app on the base has (<see cref="HubPaths"/>).
    /// </summary>
    public static InstallCodeInput CodeFor(string app, string label, string origin, bool aiOn) => new(origin, label, app,
        IsAiApp(app) ? [LinkRules.SignIn, LinkRules.Tools, LinkRules.Notify, LinkRules.AiHost] : [LinkRules.SignIn, LinkRules.Tools, LinkRules.Notify, .. aiOn ? [LinkRules.Ai] : Array.Empty<string>()],
        origin + HubPaths.Callback, origin + HubPaths.SignedOut, "admin,member");

    /// <summary>A code of the docker app that the owner can read in his own language (<c>err.store.&lt;code&gt;</c>); every other one is <c>store.failed</c>, so a text of an outside server never reaches a page.</summary>
    public static readonly IReadOnlySet<string> KnownCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        "not_found", "system_app", "no_version", "exists", "not_installed", "protected", "invalid", "invalid_link", "no_backup_dir", "install_busy", "db_not_configured", "catalog_unavailable",
        "caddy_not_connected", "caddy_unreachable", "caddy_unauthorized", "caddy_rate_limited", "caddy_bad_answer", "caddy_failed", "caddy_refused",
        "docker_off", "docker_not_connected", "docker_unreachable", "docker_unauthorized", "docker_bad_answer",
    };

    /// <summary>The codes a page shows as a problem of the connection or of Caddy (<c>store.problem.&lt;code&gt;</c>); any other is <c>other</c>.</summary>
    public static string ProblemKey(string code) => "store.problem." + (code is "docker_off" or "docker_not_connected" or "docker_unreachable" or "docker_unauthorized" or "docker_bad_answer" or "catalog_unavailable"
        or "caddy_not_connected" or "caddy_unreachable" or "caddy_unauthorized" or "caddy_rate_limited" or "caddy_bad_answer" or "caddy_failed" or "caddy_refused" ? code : "other");

    /// <summary>The apps the owner named system apps (decision 94): update only, never uninstalled. The fallback for a docker app that does not say it in its list; the one place of this list.</summary>
    private static readonly string[] SystemIds = ["julos", "docker-app", "caddy", "ai"];

    /// <summary>Whether an app is a system app: the docker app's own mark when its list has one, else the fallback list of ids.</summary>
    public static bool IsSystem(string app, bool? marked) => marked ?? SystemIds.Contains(app);

    /// <summary>The state of an address the docker app reports, as one of our words (<c>active</c>, <c>pending</c>, <c>refused</c>); null for anything else (its own codes: <c>active</c>, <c>cert_pending</c>, <c>asked</c>, <c>refused:&lt;reason&gt;</c>), so no raw code reaches a page.</summary>
    public static string? AddressWord(string? state) => state switch
    {
        "active" => "active",
        "cert_pending" or "asked" => "pending",
        { } s when s.StartsWith("refused", StringComparison.Ordinal) => "refused",
        _ => null,
    };

    public static string Code(string? code) => code is not null && KnownCodes.Contains(code) ? code : "failed";
}
