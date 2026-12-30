using System.Net;
using System.Text.Json;
using JulOS.Hub;

namespace JulOS.Desktop;

/// <summary>The one HTTP client of the desktop for another server, with the seam a test replaces to reach a stand-in (like <see cref="IssuerHttp"/> and <c>StoreHttp</c>, kept apart so a stand-in of one never answers another).</summary>
public sealed class AboutHttp
{
    public Func<IssuerNetPolicy, HttpClient> Create { get; set; } = IssuerHttp.Guarded;
}

/// <summary>
/// Reads <c>/api/about</c> of a linked app (CONTRACT-02) for the widgets it tells (decision 68): <c>GET {origin}/api/about</c>, no key, no cookie. The call is the guarded one (<see cref="IssuerHttp"/>: no redirect, no proxy of the environment, the target is checked after the name is
/// resolved, never loopback or link-local; the local network is allowed because the apps of the family live there), takes 5 seconds at most and the body is read through a stream that stops at <see cref="MaxBytes"/>: an app that sends data without end fills no memory. Only the
/// <c>widgets</c> array of an object answer is kept; what is in it is checked by <c>WidgetCatalog.FromAbout</c> when it is used, never trusted here. Any failure is a null (the old list stays).
/// </summary>
public sealed class AboutClient(AboutHttp http, IssuerSettings? settings)
{
    public const int MaxBytes = 64 * 1024;
    public static readonly TimeSpan Limit = TimeSpan.FromSeconds(5);

    /// <summary>The <c>widgets</c> of the app at <paramref name="origin"/> (an empty array when it tells none), or null when it could not be read.</summary>
    public async Task<JsonElement?> WidgetsAsync(string origin, CancellationToken ct)
    {
        if (await ReadAsync(origin, ct) is not { } root) return null;
        return root.TryGetProperty("widgets", out var w) && w.ValueKind == JsonValueKind.Array ? w.Clone() : JsonDocument.Parse("[]").RootElement.Clone();
    }

    /// <summary>
    /// The widgets of the app at <paramref name="origin"/> and whether it is known to be too old for a desk with several accounts: it names its base and does not say <c>embed.deskAs</c> (base decision 1156). Null when it could not be read.
    /// </summary>
    public async Task<(JsonElement Widgets, bool TooOld)?> DeskAboutAsync(string origin, CancellationToken ct)
    {
        if (await ReadAsync(origin, ct) is not { } root) return null;
        var widgets = root.TryGetProperty("widgets", out var w) && w.ValueKind == JsonValueKind.Array ? w.Clone() : JsonDocument.Parse("[]").RootElement.Clone();
        var takes = root.TryGetProperty("embed", out var embed) && embed.ValueKind == JsonValueKind.Object && embed.TryGetProperty("deskAs", out var word) && word.ValueKind == JsonValueKind.True;
        return (widgets, !takes && (root.TryGetProperty("base", out _) || root.TryGetProperty("baseVersion", out _)));
    }

    /// <summary>
    /// How the app at <paramref name="origin"/> wants to be connected (<c>connect</c> of its about, base decision 772), or null when it answers no such block or a bad one (the caller then keeps its own values). The same bounded, guarded read as the widgets: 5 seconds, 64 kB, no
    /// redirect, never loopback or link-local. What is in the block is checked by <see cref="ParseConnect"/>; nothing of it is trusted before.
    /// </summary>
    public async Task<AboutConnect?> ConnectAsync(string origin, CancellationToken ct) =>
        await ReadAsync(origin, ct) is { } root && root.TryGetProperty("connect", out var block) ? ParseConnect(block) : null;

    /// <summary>
    /// What the app at <paramref name="origin"/> says of its base (<c>baseVersion</c>; the base's about names the same field <c>base</c>, read when the first is not there), for the rule that an app too old is not linked (<see cref="JulOS.Links.BaseVersions.TooOld"/>). Null: the about could not be read
    /// (not running yet, no answer, a bad body). The same bounded, guarded read as the others. The text is kept as it is: only <c>BaseVersions</c> judges it.
    /// </summary>
    public async Task<JulOS.Links.BaseVersions.Seen?> BaseVersionAsync(string origin, CancellationToken ct)
    {
        if (await ReadAsync(origin, ct) is not { } root) return null;
        foreach (var name in new[] { "baseVersion", "base" })
            if (root.TryGetProperty(name, out var v)) return new(true, v.ValueKind == JsonValueKind.String ? v.GetString() : null);
        return JulOS.Links.BaseVersions.Seen.Absent;
    }

    /// <summary>The <c>version</c> and the base (<c>baseVersion</c>, else <c>base</c>) the app at <paramref name="origin"/> tells in its about, each null when missing or not a text of at most 64 characters; null when the about could not be read (the diagnose page, never a guess).</summary>
    public async Task<(string? Version, string? Base)?> VersionsAsync(string origin, CancellationToken ct)
    {
        if (await ReadAsync(origin, ct) is not { } root || root.ValueKind != JsonValueKind.Object) return null;
        static string? Text(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: >= 1 and <= 64 } t && !t.Any(char.IsControl) ? t : null;
        return (Text(root, "version"), Text(root, "baseVersion") ?? Text(root, "base"));
    }

    /// <summary>
    /// The block <c>connect {back, roles, scopes}</c> as far as it is good, else null (all or nothing: a half-wrong block is not guessed at). <c>back</c> is a path of the app itself (<c>/</c>, no second slash, no scheme, no backslash, no control character, at most 200); <c>roles</c> are 1 to
    /// <see cref="Base.Accounts.ConnectRules.MaxRolesInExtra"/> distinct role keys of the base's form; <c>scopes</c> are at most <see cref="Base.Accounts.ConnectOptions.MaxScopes"/> distinct words of <see cref="JulOS.Store.StoreRules.ScopeOk"/>.
    /// </summary>
    public static AboutConnect? ParseConnect(JsonElement block)
    {
        if (block.ValueKind != JsonValueKind.Object) return null;
        if (!block.TryGetProperty("back", out var back) || back.ValueKind != JsonValueKind.String || !LocalPath(back.GetString())) return null;
        if (!block.TryGetProperty("roles", out var roles) || roles.ValueKind != JsonValueKind.Array || !block.TryGetProperty("scopes", out var scopes) || scopes.ValueKind != JsonValueKind.Array) return null;
        if (roles.GetArrayLength() is < 1 or > Base.Accounts.ConnectRules.MaxRolesInExtra || scopes.GetArrayLength() > Base.Accounts.ConnectOptions.MaxScopes) return null;
        var r = roles.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : null).ToList();
        var sc = scopes.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : null).ToList();
        if (r.Any(x => !Base.Accounts.ConnectRules.RoleKeyOk(x)) || sc.Any(x => !JulOS.Store.StoreRules.ScopeOk(x)) || r.Distinct().Count() != r.Count || sc.Distinct().Count() != sc.Count) return null;
        return new AboutConnect(back.GetString()!, [.. r.OfType<string>()], [.. sc.OfType<string>()]);
    }

    /// <summary>A path of the app's own server: starts with one slash, no scheme, no host, no backslash, no control character, no dot segment, at most 200.</summary>
    internal static bool LocalPath(string? path) =>
        path is { Length: >= 1 and <= 200 } && path[0] == '/' && !path.StartsWith("//", StringComparison.Ordinal) && !path.Contains('\\') && !path.Contains("://", StringComparison.Ordinal)
        && !path.Any(char.IsControl) && !path.Split('/').Any(seg => seg is ".." or ".");

    /// <summary>
    /// The roles a foreign app declares at its own <c>GET {origin}/api</c> (decision 129): the same bounded, guarded read as the about (5 seconds, 64 kB, no redirect, never loopback or link-local; the name is checked after it is resolved, so a name that points to an inner address
    /// reads nothing). Null when the app does not answer, answers anything but an object, has no <c>roles</c> list or a wrong one (see <see cref="ParseRoles"/>): the caller then keeps the roles it has.
    /// </summary>
    public async Task<string[]?> DeclaredRolesAsync(string origin, CancellationToken ct) =>
        await ReadAsync(origin, ct, "/api") is { } root ? ParseRoles(root) : null;

    /// <summary>
    /// The <c>roles</c> of an answer, most powerful first: an array of 1 to <see cref="AppRules.MaxRoles"/> distinct role keys (<see cref="IssuerRules.RoleOk"/>), each a text or an object with a text <c>key</c>. All or nothing: one wrong entry, an empty list or a list that is not an array
    /// is null (the app said nothing usable), never a guess.
    /// </summary>
    public static string[]? ParseRoles(JsonElement root)
    {
        if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("roles", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() is < 1 or > AppRules.MaxRoles) return null;
        var roles = new List<string>();
        foreach (var item in list.EnumerateArray())
        {
            var key = item.ValueKind == JsonValueKind.String ? item.GetString() : item.ValueKind == JsonValueKind.Object && item.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null;
            if (!IssuerRules.RoleOk(key) || roles.Contains(key!)) return null;
            roles.Add(key!);
        }
        return [.. roles];
    }

    private async Task<JsonElement?> ReadAsync(string origin, CancellationToken ct, string path = "/api/about")
    {
        try
        {
            using var limit = CancellationTokenSource.CreateLinkedTokenSource(ct);
            limit.CancelAfter(Limit);
            using var client = http.Create(IssuerNetPolicy.For(true, settings is null ? null : await settings.GetAsync(ct)));
            client.Timeout = System.Threading.Timeout.InfiniteTimeSpan;          // the limit is ours, above
            using var request = new HttpRequestMessage(HttpMethod.Get, origin.TrimEnd('/') + path);
            request.Headers.Accept.ParseAdd("application/json");
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, limit.Token);
            if (response.StatusCode != HttpStatusCode.OK || response.Content.Headers.ContentLength > MaxBytes) return null;
            await using var stream = await response.Content.ReadAsStreamAsync(limit.Token);
            using var ms = new MemoryStream();
            var buffer = new byte[4096];
            int n;
            while ((n = await stream.ReadAsync(buffer, limit.Token)) > 0)
            {
                if (ms.Length + n > MaxBytes) return null;
                ms.Write(buffer, 0, n);
            }
            using var doc = JsonDocument.Parse(ms.ToArray());
            return doc.RootElement.ValueKind == JsonValueKind.Object ? doc.RootElement.Clone() : null;
        }
        catch (OperationCanceledException) when (ct.IsCancellationRequested) { throw; }
        catch (Exception e) when (e is HttpRequestException or OperationCanceledException or JsonException or IOException) { return null; }
    }
}

/// <summary>What an app says about how it wants to be connected (<c>connect</c> of its about): the return path of its connect page, the roles it sends as <c>signin_roles</c> and the rights it may ask the hub for. Checked by <see cref="AboutClient.ParseConnect"/>.</summary>
public sealed record AboutConnect(string Back, IReadOnlyList<string> Roles, IReadOnlyList<string> Scopes);
