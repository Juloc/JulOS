using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Web;
using JulOS.Hub;
using JulOS.Links;

namespace JulOS.Store;

/// <summary>
/// The pure rules of the store (decisions 37 to 40): the form of an app id and of an address, what an install of the store asks of the link (the code), and which outcomes of a job of the docker app are a success. No database, no network.
/// </summary>
public static partial class StoreRules
{
    [GeneratedRegex("^[a-z0-9][a-z0-9-]{0,59}$")] private static partial Regex AppShape();
    [GeneratedRegex("^[a-z][a-z0-9-]{0,31}$")] private static partial Regex SymbolShape();
    [GeneratedRegex("^[a-z]{2,20}$")] private static partial Regex ScopeShape();
    [GeneratedRegex("^(?=.{1,253}$)([a-z0-9]([a-z0-9-]{0,61}[a-z0-9])?\\.)+[a-z]{2,63}$")] private static partial Regex HostShape();

    public const string Home = "home", Internet = "internet";

    public static bool AppOk(string? app) => app is not null && AppShape().IsMatch(app);

    /// <summary>The form of a symbol the docker app names: a kit icon name (the sprite may not know it, the page then falls back to the first letter).</summary>
    public static bool SymbolOk(string? symbol) => symbol is not null && SymbolShape().IsMatch(symbol);

    /// <summary>A full host name, lower case: at least two labels, no port, no path (the docker app makes the route for exactly this name).</summary>
    public static bool HostOk(string? host) => host is not null && HostShape().IsMatch(host);

    /// <summary>The most hub rights an app may declare in the docker app's list (more is a wrong list: none is read).</summary>
    public const int MaxHubScopes = 8;

    /// <summary>The form of a declared hub right (<c>^[a-z]{2,20}$</c>); whether JulOS offers it is <see cref="RightsFor"/>.</summary>
    public static bool ScopeOk(string? scope) => scope is not null && ScopeShape().IsMatch(scope);

    public static bool ReachOk(string? reach) => reach is Home or Internet;

    /// <summary>The origin an app of this host is reached at, and the one its install code is made for.</summary>
    public static string OriginOf(string host) => "https://" + host;

    /// <summary>The reasons the docker app may refuse a renew with (from the version that says <c>renewKeeps</c>): each has a sentence of its own.</summary>
    public static bool RenewRefusal(string? code) => code is "own_changes" or "database_major" or "not_newer" or "not_released";

    /// <summary>The name an app is shown with: its label; without one (or with the bare id as label) the id as a name ("to-do" is "To-Do").</summary>
    public static string NameOf(string? label, string id) => !string.IsNullOrEmpty(label) && label != id ? label
        : string.Join('-', id.Split('-').Select(part => part.Length == 0 ? part : char.ToUpperInvariant(part[0]) + part[1..]));

    /// <summary>The words the owner sees for the end of a job: the codes of its outcome that mean the app is running.</summary>
    public static bool Succeeded(string? outcome) => outcome is "ok" or "ok_no_address" or "ok_address_pending" or "address_failed" or "data_left";

    /// <summary>The most entries of <c>kept</c> (what an uninstall left behind) and the longest one: more or longer is cut, never trusted (docker app 0.2.1-dev.15).</summary>
    public const int MaxKept = 20, MaxKeptLength = 100;

    /// <summary>The <c>kept</c> list of a job read tolerantly: not an array is none, an item that is no text or is empty is left out, every text is cut to <see cref="MaxKeptLength"/> characters (without control characters), at most <see cref="MaxKept"/>. It is only ever shown as text.</summary>
    public static IReadOnlyList<string> KeptOf(System.Text.Json.JsonElement job) =>
        job.ValueKind == System.Text.Json.JsonValueKind.Object && job.TryGetProperty("kept", out var list) && list.ValueKind == System.Text.Json.JsonValueKind.Array
            ? [.. list.EnumerateArray().Where(x => x.ValueKind == System.Text.Json.JsonValueKind.String).Select(x => new string([.. (x.GetString() ?? "").Where(ch => !char.IsControl(ch))]).Trim()).Where(t => t.Length > 0).Select(t => t.Length > MaxKeptLength ? t[..MaxKeptLength] : t).Take(MaxKept)]
            : [];

    /// <summary>The catalog id of the AI app (decision 113): its install by the store makes it THE AI app of JulOS.</summary>
    public const string AiApp = "ai";

    /// <summary>Whether an install of this app carries the right <see cref="LinkRules.AiHost"/> (only the AI app does).</summary>
    public static bool IsAiApp(string app) => app == AiApp;

    /// <summary>
    /// The rights an install or a connect of the store gives, in this order: sign-in, the tools of the AI app, the notices and the error reports (<c>report</c>, decision 133), the AI only when the AI app is connected (the install code asks for an entry there, which fails otherwise), and what the app
    /// DECLARES it needs (<paramref name="declared"/>, the docker app's <c>hubScopes</c>), cut to what JulOS offers a store code (<see cref="LinkRules.Cap"/> with <c>byStore</c>: an unknown word is dropped). <c>aihost</c> belongs to the AI app alone: another app that declares it does not get it;
    /// the AI app gets <c>aihost</c> instead of <c>ai</c> (decision 113: it is the AI app, so it gets no entry at itself, and the right makes it THE AI app and lets it hand JulOS its key). The one place of this rule: the install code and the pages that show the rights both read it.
    /// </summary>
    public static string[] RightsFor(string app, bool aiOn, IEnumerable<string>? declared)
    {
        var ai = IsAiApp(app);
        string[] basic = ai ? [LinkRules.SignIn, LinkRules.Tools, LinkRules.Notify, LinkRules.Report, LinkRules.AiHost] : [LinkRules.SignIn, LinkRules.Tools, LinkRules.Notify, LinkRules.Report, .. aiOn ? [LinkRules.Ai] : Array.Empty<string>()];
        var more = (declared ?? []).Where(d => d == LinkRules.AiHost ? ai : d != LinkRules.Ai || (aiOn && !ai));
        string[] wanted = [.. basic, .. more];
        var offered = LinkRules.Cap(wanted, byStore: true);          // what JulOS offers a store code: an unknown word goes; the order stays the one above
        return [.. wanted.Distinct().Where(offered.Contains)];
    }

    /// <summary>A right that gives an app much: the owner sees it marked on the page that asks him (the machines, the agents, the vault, the Google client, the AI app's own right).</summary>
    public static bool IsStrong(string scope) => scope is LinkRules.Agent or LinkRules.Hosts or LinkRules.Vault or LinkRules.AiHost or LinkRules.Google or LinkRules.Updates;

    /// <summary>
    /// The rights the docker app's door (decision 119) puts in a code and the ones it leaves to the owner's tap: <see cref="RightsFor"/> split at <see cref="IsStrong"/>. The code carries the plain rights (sign-in, tools, notices, the AI's entry); a strong one the app declares (agents, machines,
    /// vault) and, for the AI app, its own role <c>aihost</c> come back as <c>Pending</c>, and the store's tile offers one tap to grant them (<see cref="Missing"/>).
    /// </summary>
    public static (string[] Granted, string[] Pending) DoorRights(string app, bool aiOn, IEnumerable<string>? declared)
    {
        var all = RightsFor(app, aiOn, declared);
        return ([.. all.Where(r => !IsStrong(r))], [.. all.Where(IsStrong)]);
    }

    /// <summary>The system apps whose link the owner made on the consent page, not the store (they are never linked in place, <see cref="Connectable"/>): the tap gives them what they declare (decision 138). JulOS itself is not one of them.</summary>
    public static bool IsGrantSystem(string app) => app is "docker-app" or "caddy";

    /// <summary>
    /// What the tile's one tap grants: the strong rights an app declares (<see cref="RightsFor"/>) that its live link does not hold, order as declared. For the system apps <see cref="IsGrantSystem"/> (docker app, Caddy) the plain rights too (sign-in, tools, notices, error reports),
    /// the ones the consent page did not give; a strong right only when the catalog declares it, as for every app.
    /// </summary>
    public static string[] Missing(string app, IEnumerable<string>? declared, IEnumerable<string> linkScopes) =>
        [.. RightsFor(app, false, declared).Where(r => (IsGrantSystem(app) || IsStrong(r)) && !linkScopes.Contains(r))];

    /// <summary>The install code an install or a connect of the store asks for: <see cref="RightsFor"/> for the address of the app. The sign-in addresses are those every app on the base has (<see cref="HubPaths"/>).</summary>
    public static InstallCodeInput CodeFor(string app, string label, string origin, bool aiOn, IEnumerable<string>? declared = null, string? roles = null) => new(origin, label, app, RightsFor(app, aiOn, declared),
        origin + HubPaths.Callback, origin + HubPaths.SignedOut, roles ?? DefaultRoles);

    /// <summary>The roles a store code gives the sign-in client when the app does not say its own (the connect block of its about).</summary>
    public const string DefaultRoles = "admin,member";

    /// <summary>
    /// What an app declares it needs, from its two sources: the docker app's catalog (<c>hubScopes</c>, what the tile shows the owner BEFORE his tap) and the connect block of the app's own about. The about adds the plain rights; a strong right (<see cref="IsStrong"/>) comes only when the
    /// catalog declares it too, so an app that runs cannot widen what the owner saw on the tile by what it says about itself. The result goes to <see cref="RightsFor"/>, which cuts it again.
    /// </summary>
    public static IReadOnlyList<string> DeclaredFor(IEnumerable<string>? catalog, IEnumerable<string>? about)
    {
        var fromCatalog = (catalog ?? []).ToList();
        return [.. fromCatalog, .. (about ?? []).Where(a => !IsStrong(a) && !fromCatalog.Contains(a))];
    }

    /// <summary>The apps the store never links in place: JulOS itself, the docker app and Caddy (the docker app refuses a connect of the last two).</summary>
    private static readonly string[] NotConnectable = ["julos", "docker-app", "caddy"];

    /// <summary>Whether the store may link a running app of this id in place (<c>Connect</c>).</summary>
    public static bool Connectable(string app) => !NotConnectable.Contains(app);

    /// <summary>
    /// The address an installed app that the store did not make is opened at, from the origins the desk trusts (<see cref="JulOS.Links.AppOrigins"/>): the one whose first host label is the app's id (the docker app proposes <c>id.domain</c>), and only when exactly one does.
    /// Never from a request, http or https only (the list holds origins).
    /// </summary>
    public static string? OriginFor(string app, IEnumerable<string> origins)
    {
        var found = origins.Where(o => Uri.TryCreate(o, UriKind.Absolute, out var u) && u.Scheme is "http" or "https" && u.Host.Split('.')[0] == app).Take(2).ToList();
        return found.Count == 1 ? found[0] : null;
    }

    // ---- the reason of a failed job (decision 156) ----

    /// <summary>The longest reason of a failed job that is kept and shown.</summary>
    public const int MaxReason = 200;

    [GeneratedRegex(@"://[^\s/]*@|\b(password|passwd|passwort|kennwort|pwd|secret|token|api[-_ ]?key|key|authorization|credential)s?[""']?\s*[=:]\s*\S|\bbearer\s+\S{8,}|\b(cak|bat|jos_inst|ghp|gho|ghs|github_pat|glpat|sk)[-_][A-Za-z0-9_\-]{6,}|\beyJ[A-Za-z0-9_\-]{8,}\.|-----BEGIN |(?=[A-Za-z0-9_+/=\-]*[0-9])(?=[A-Za-z0-9_+/=\-]*[A-Za-z])[A-Za-z0-9_+/=\-]{32,}", RegexOptions.IgnoreCase, 200)]
    private static partial Regex SecretInWords();

    /// <summary>
    /// A reason as it is shown: one line of plain text (control and invisible characters out, runs of blanks as one), cut at <see cref="MaxReason"/>. A text with something that looks like a secret (a password or token with its value, an address with credentials, a long key)
    /// is not shown at all. Only ever written as text, never as markup.
    /// </summary>
    public static string? ReasonText(string? text)
    {
        if (text is null) return null;
        if (text.Length > 2000) text = text[..2000];          // far more than is shown: enough to judge it
        var flat = new string([.. text.Where(ch => char.GetUnicodeCategory(ch) != System.Globalization.UnicodeCategory.Format).Select(ch => char.IsControl(ch) || char.IsWhiteSpace(ch) ? ' ' : ch)]);
        var clean = string.Join(' ', flat.Split(' ', StringSplitOptions.RemoveEmptyEntries));
        if (clean.Length == 0) return null;
        try { if (SecretInWords().IsMatch(clean)) return null; }
        catch (RegexMatchTimeoutException) { return null; }
        return Prose(clean, MaxReason);
    }

    // ---- images and facts of an entry (decision of 19 December: icons, screenshots, category, homepage, start path) ----

    /// <summary>The most screenshots of an entry, the biggest image JulOS takes from the docker app's door and the longest category and caption it shows.</summary>
    public const int MaxShots = 6, MaxImageBytes = 256 * 1024, MaxCategory = 40, MaxCaption = 200, MaxPath = 200;

    /// <summary>The longest answer of the docker app JulOS reads (the list carries the words of every app), and the bounds of the facts of an entry (<see cref="AppAbout"/>).</summary>
    public const int MaxAnswer = 4_000_000, MaxDescription = 2000, MaxNotes = 2000, MaxFeature = 160, MaxFeatures = 12, MaxSource = 40, MaxVersion = 64;

    /// <summary>A version as text: at most <see cref="MaxVersion"/> characters without control characters; else none.</summary>
    public static string? VersionOf(string? version) => Plain(version, MaxVersion);

    /// <summary>The limits of a source (the docker app's own): how many it keeps, its name, address, branch, folder and token.</summary>
    public const int MaxSources = 20, MaxSourceName = 50, MaxSourceAddress = 300, MaxBranch = 100, MaxFolder = 200, MaxToken = 500;

    /// <summary>A text of one line as it is shown: without control characters, cut at <paramref name="max"/>.</summary>
    public static string Line(string? text, int max)
    {
        var clean = new string([.. (text ?? "").Where(ch => !char.IsControl(ch))]).Trim();
        return clean.Length <= max ? clean : clean[..max];
    }

    /// <summary>The name of a source in the list of sources.</summary>
    public static string SourceNameOf(string? name) => Line(name, MaxSourceName);

    /// <summary>The name of a source: text of 1 to <see cref="MaxSource"/> characters without control characters; else none.</summary>
    public static string? SourceOf(string? source) => Plain(source, MaxSource);

    /// <summary>A longer text of an entry: control characters go (a line break stays), trimmed, cut at <paramref name="max"/>; nothing left is none. Only ever shown as text.</summary>
    public static string? Prose(string? text, int max)
    {
        if (text is null) return null;
        var clean = new string([.. text.Where(ch => ch == '\n' || !char.IsControl(ch))]).Trim();
        if (clean.Length > max) clean = clean[..(char.IsHighSurrogate(clean[max - 1]) ? max - 1 : max)].TrimEnd() + "\u2026";
        return clean.Length == 0 ? null : clean;
    }

    /// <summary>A day (<c>2026-12-31</c>, or a full ISO 8601 time) from the year 2000 on, in UTC; anything else is none.</summary>
    public static DateTimeOffset? DayOf(string? value) =>
        value is { Length: >= 10 and <= 40 } && value[4] == '-' && value[7] == '-'
        && DateTimeOffset.TryParse(value, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var at) && at.Year >= 2000 ? at : null;

    /// <summary>The door's own address of an app's icon (the end of <c>/api/install/v1</c>): what JulOS asks for, made here and never taken from an entry.</summary>
    public static string IconDoor(string app) => "/apps/" + app + "/icon";

    /// <summary>The door's own address of an app's screenshot <paramref name="n"/>.</summary>
    public static string ShotDoor(string app, int n) => "/apps/" + app + "/screenshots/" + n.ToString(System.Globalization.CultureInfo.InvariantCulture);

    /// <summary>The address of JulOS's own image route the browser loads (never a foreign one): <c>/store/media/{app}/icon</c> or <c>/store/media/{app}/screenshots/{n}</c>.</summary>
    public static string MediaPath(string app, int? shot = null) => "/store/media/" + app + (shot is { } n ? "/screenshots/" + n.ToString(System.Globalization.CultureInfo.InvariantCulture) : "/icon");

    /// <summary>The number of a screenshot in the route (0 to <see cref="MaxShots"/> - 1).</summary>
    public static bool ShotOk(int n) => n is >= 0 and < MaxShots;

    /// <summary>Whether an entry's <c>iconUrl</c> is the door's icon of this very app (the exact path of the contract); anything else is "no icon".</summary>
    public static bool IconOk(string app, string? iconUrl) => iconUrl is not null && iconUrl == DockerAppClient.Prefix + IconDoor(app);

    /// <summary>The number a screenshot's <c>url</c> ends in when it is the door's screenshot of this app (<c>/api/install/v1/apps/{app}/screenshots/{n}</c>, n 0 to 5, no leading zero); else null.</summary>
    public static int? ShotIndex(string app, string? url)
    {
        var head = DockerAppClient.Prefix + "/apps/" + app + "/screenshots/";
        if (url is null || !url.StartsWith(head, StringComparison.Ordinal) || url.Length != head.Length + 1) return null;
        return url[^1] is >= '0' and <= '5' ? url[^1] - '0' : null;
    }

    private static string? Plain(string? text, int max) => text?.Trim() is { Length: > 0 } t && t.Length <= max && !t.Any(char.IsControl) ? t : null;

    /// <summary>The category: text of 1 to 40 characters without control characters; else none. Only ever shown as text.</summary>
    public static string? CategoryOf(string? category) => Plain(category, MaxCategory);

    /// <summary>A screenshot's caption: text of 1 to 200 characters without control characters; else none. Only ever shown as text.</summary>
    public static string? CaptionOf(string? caption) => Plain(caption, MaxCaption);

    /// <summary>The homepage: an absolute <c>https</c> address with a host, no user, no fragment, no space, backslash or control character, at most 300 characters; else none. It is only ever an external link (<c>noopener noreferrer</c>).</summary>
    public static string? HomepageOf(string? homepage) =>
        homepage is { Length: > 0 and <= 300 } && homepage.All(ch => ch > ' ' && ch < '\u007f' && ch != '\\' && ch != '#' && ch != '"' && ch != '<' && ch != '>' && ch != '\'')
        && Uri.TryCreate(homepage, UriKind.Absolute, out var uri) && uri.Scheme == Uri.UriSchemeHttps && uri.UserInfo.Length == 0 && uri.Host.Length > 0 ? homepage : null;

    [GeneratedRegex("^/(?:[A-Za-z0-9._~-]+/)*[A-Za-z0-9._~-]*$")] private static partial Regex PathShape();

    /// <summary>The start path: begins with one "/", only letters, digits and <c>. _ ~ -</c> between slashes, no empty or dot segment, at most 200 characters; else none (no query, no fragment, no markup is ever made from it).</summary>
    public static string? PathOf(string? path) =>
        path is { Length: > 0 and <= MaxPath } && PathShape().IsMatch(path) && !path.Split('/').Any(seg => seg is "." or "..") && !path.Contains("//", StringComparison.Ordinal) ? path : null;

    /// <summary>The address an app is opened at: its origin and, when it has a clean start path, the path (a root path "/" adds nothing).</summary>
    public static string? WithPath(string? origin, string? path) => origin is null ? null : PathOf(path) is { } p && p != "/" ? origin.TrimEnd('/') + p : origin;

    /// <summary>The type of an image by its first bytes, <c>image/png</c>, <c>image/webp</c> or <c>image/jpeg</c>; anything else (svg, html, gif, a short body) is null. The header of the other server is never believed.</summary>
    public static string? ImageType(ReadOnlySpan<byte> b)
    {
        if (b.Length >= 8 && b[..8].SequenceEqual(new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A })) return "image/png";
        if (b.Length >= 3 && b[0] == 0xFF && b[1] == 0xD8 && b[2] == 0xFF) return "image/jpeg";
        if (b.Length >= 12 && b[..4].SequenceEqual("RIFF"u8) && b.Slice(8, 4).SequenceEqual("WEBP"u8)) return "image/webp";
        return null;
    }

    // ---- foreign apps (decision 129): the sign-in client of an app of another platform ----

    /// <summary>The names under which a bare, one-label parent is accepted (a local network without a domain of its own).</summary>
    private static readonly string[] LocalParents = ["local", "lan", "test", "internal"];

    /// <summary>The first labels of a registry's own two-label suffix (<c>co.uk</c>, <c>com.au</c>): a parent that is one of these is a public suffix and belongs to nobody, so no app can be placed under it. A short list, not a public-suffix database.</summary>
    private static readonly string[] SuffixFirstLabels = ["co", "com", "org", "net", "gov", "edu", "ac", "or", "ne", "go"];

    /// <summary>
    /// The parent a foreign app's host must lie under: the docker app's host minus exactly ONE label (the stack's own address rule, <see cref="PlainHost"/>: the apps are <c>&lt;name&gt;.&lt;parent&gt;</c>). The parent must keep at least two labels and be no registry suffix
    /// (<c>docker.co.uk</c> has none: <c>co.uk</c> is shared by everybody); a one-label parent is accepted only for the names of a local network. Null when there is none.
    /// </summary>
    public static string? ParentOf(string? dockerHost)
    {
        if (!HostOk(dockerHost) || !dockerHost!.Contains('.')) return null;
        var parent = dockerHost[(dockerHost.IndexOf('.') + 1)..];
        if (LocalParents.Contains(parent)) return parent;
        var labels = parent.Split('.');
        if (labels.Length < 2) return null;
        return labels.Length == 2 && labels[1].Length == 2 && SuffixFirstLabels.Contains(labels[0]) ? null : parent;
    }

    /// <summary>Whether a host lies strictly under the parent of the docker app's host (a sibling of it, or deeper), as the stack's own address rule has it.</summary>
    public static bool UnderParent(string host, string? dockerHost) =>
        ParentOf(dockerHost) is { } parent && host.Length > parent.Length + 1 && host.EndsWith("." + parent, StringComparison.Ordinal);

    /// <summary>The client id a foreign app gets: its id in the docker app's catalog when that is a slug of the sign-in centre (2 to 40, no dash at either end, never the shape of a made client id), else null.</summary>
    public static string? ClientIdOf(string? app) => app is not null && AppOk(app) && IssuerRules.SlugOk(app) ? app : null;

    /// <summary>A code of the docker app that the owner can read in his own language (<c>err.store.&lt;code&gt;</c>); every other one is <c>store.failed</c>, so a text of an outside server never reaches a page.</summary>
    public static readonly IReadOnlySet<string> KnownCodes = new HashSet<string>(StringComparer.Ordinal)
    {
        "own_changes", "database_major", "not_newer", "not_released", "not_found", "system_app", "no_version", "exists", "not_installed", "protected", "invalid", "invalid_link", "no_backup_dir", "install_busy", "db_not_configured", "catalog_unavailable",
        "caddy_not_connected", "caddy_unreachable", "caddy_unauthorized", "caddy_rate_limited", "caddy_bad_answer", "caddy_failed", "caddy_refused", "host_taken", "link_no_place", "no_stack_address", "not_stack_address",
        "docker_off", "docker_not_connected", "docker_unreachable", "docker_unauthorized", "docker_bad_answer", "no_page",
        "person_required", "unknown_person", "forbidden", "source_address_not_allowed", "too_many_sources", "source_exists", "confirm_needed", "no_sources_door",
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

    /// <summary>
    /// The host name of an address the docker app says a stack has (a host name or an origin): lower case, https and no port when it is an origin, and a full host name (<see cref="HostOk"/>); null for anything else. The code of the store is bound to <c>https://host</c>,
    /// so only such an address can be the app's own.
    /// </summary>
    public static string? AddressHost(string? address)
    {
        if (string.IsNullOrWhiteSpace(address)) return null;
        var a = address.Trim().ToLowerInvariant();
        if (a.Contains("://"))
        {
            if (!Uri.TryCreate(a, UriKind.Absolute, out var u) || u.Scheme != "https" || !u.IsDefaultPort || u.PathAndQuery != "/" || u.UserInfo.Length > 0) return null;
            a = u.Host;
        }
        return HostOk(a) ? a : null;
    }

    /// <summary>
    /// The plain name an app gets under the store's domain when a connect finds no address of its own: <c>&lt;app id&gt;.&lt;domain&gt;</c>, never the docker app's deduped proposal (<c>ai-2</c>: a connect that invents such a name links the app at an address it never had). The domain is the proposal's
    /// <c>domain</c>, else what stands after the first label of its host. Null when no usable name comes out (the caller then keeps the proposal's host).
    /// </summary>
    public static string? PlainHost(string app, string proposalHost, string? domain)
    {
        var rest = HostOk(domain) ? domain : proposalHost.Contains('.') ? proposalHost[(proposalHost.IndexOf('.') + 1)..] : null;
        var plain = rest is null ? null : app + "." + rest;
        return HostOk(plain) ? plain : null;
    }

    /// <summary>
    /// Whether an app is linked at the place it runs (docs/STORE-LINK.md "Re-link at the right address"): a live link that names it by its id AND, when the stack says where it is (<paramref name="stackOrigin"/>), sits at that origin. A link at another origin (the app moved from
    /// <c>ai-2</c> to <c>ai</c>) does not count: the tile shows Connect again.
    /// </summary>
    public static bool LinkedAtStack(string app, IEnumerable<(string App, string Origin)> live, string? stackOrigin) =>
        live.Any(l => l.App == app && (stackOrigin is null || string.Equals(l.Origin, stackOrigin, StringComparison.OrdinalIgnoreCase)));

    /// <summary>Whether a connect of an app that is linked already makes a new link: the owner typed an address (<paramref name="typedHost"/>) whose origin no live link of the app sits at. No address, or the address of a live link: no.</summary>
    public static bool MovesLink(string app, IEnumerable<(string App, string Origin)> live, string? typedHost) =>
        typedHost is not null && HostOk(typedHost) && OriginOf(typedHost) is { } origin && !live.Any(l => l.App == app && string.Equals(l.Origin, origin, StringComparison.OrdinalIgnoreCase));

    /// <summary>
    /// The rights an app declares that the base may add to its link at <paramref name="origin"/> (<c>IDeclaredScopes</c>): the strong ones of <see cref="Missing"/> for a link of none, and only when the app's stack runs at that very address (<paramref name="stackOrigin"/>); else none.
    /// </summary>
    public static string[] Declared(string app, IEnumerable<string>? hubScopes, string? stackOrigin, string origin) =>
        stackOrigin is not null && string.Equals(stackOrigin, origin, StringComparison.OrdinalIgnoreCase) ? Missing(app, hubScopes, []) : [];

    /// <summary>
    /// The one link a grant may widen (decisions 119 and 138): a link the STORE made (<c>by_store</c>) at the address the app's stack runs at. With no stack address (the docker app does not say where the app runs) there is none: a link somebody planted at an address of their choice must never
    /// be the one a tap gives rights to. For the docker app and Caddy (<see cref="IsGrantSystem"/>) the owner linked them on the consent page: there the live link at the stack address counts whoever made it, and for the docker app, with no stack address, the link at the setting
    /// <c>store.dockerapp_origin</c> (<paramref name="dockerOrigin"/>). Null when there is no such link.
    /// </summary>
    public static (string App, string Origin, string[] Scopes, Guid Id, bool ByStore)? GrantLink(string app, IEnumerable<(string App, string Origin, string[] Scopes, Guid Id, bool ByStore)> mine, string? stackOrigin, string? dockerOrigin = null)
    {
        var system = IsGrantSystem(app);
        var at = stackOrigin ?? (app == "docker-app" ? dockerOrigin : null);
        return at is null ? null : mine.Where(l => (l.ByStore || system) && string.Equals(l.Origin, at, StringComparison.OrdinalIgnoreCase)).Select(l => ((string App, string Origin, string[] Scopes, Guid Id, bool ByStore)?)l).FirstOrDefault();
    }

    /// <summary>
    /// For the ONE right <c>google</c> only (decision 160): a link the owner made on the consent page (never one of the store, which <see cref="GrantLink"/> already takes) counts too, when the app has exactly one live link and it sits at exactly the address the docker app's catalog names for its stack
    /// (<paramref name="catalogOrigin"/>). The address proves the app: the connect sends the key only to that origin. With no such address, a second link of the app or a link elsewhere: null.
    /// </summary>
    public static (string App, string Origin, string[] Scopes, Guid Id, bool ByStore)? GoogleConsentLink(string app, IEnumerable<(string App, string Origin, string[] Scopes, Guid Id, bool ByStore)> live, string? catalogOrigin)
    {
        if (catalogOrigin is null) return null;
        var mine = live.Where(l => l.App == app).Take(2).ToList();
        return mine.Count == 1 && !mine[0].ByStore && string.Equals(mine[0].Origin, catalogOrigin, StringComparison.OrdinalIgnoreCase) ? mine[0] : null;
    }

    /// <summary>
    /// The address a running app is reached at, for the link of a connect (docs/STORE-LINK.md): the address its stack says it has (<paramref name="stackAddress"/>, the docker app's <c>address</c>: it links the app there), else the host of its last install or connect here that succeeded (never one of a failed job), else the
    /// one origin of the desk that fits its id (<see cref="OriginFor"/>, https only); null when none is known and the proposal of Caddy decides. The code is bound to this very address: a mismatch with where the app really is burns the code.
    /// </summary>
    public static string? KnownHost(string app, string? lastHost, IEnumerable<string> deskOrigins, string? stackAddress)
    {
        if (AddressHost(stackAddress) is { } own) return own;
        if (HostOk(lastHost)) return lastHost;
        if (OriginFor(app, deskOrigins) is { } origin && origin.StartsWith("https://", StringComparison.Ordinal) && AddressHost(origin) is { } host) return host;
        return null;
    }
}
