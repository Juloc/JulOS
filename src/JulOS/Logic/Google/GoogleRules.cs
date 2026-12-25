using System.Text.Json;
using Base.Accounts;

namespace JulOS.Google;

/// <summary>What the form of the owner says once it is read: the client id, the secret (null: keep the stored one) and the return addresses (what is posted is what is stored), or the fields that are wrong.</summary>
public sealed record GoogleRead(string ClientId, string? Secret, IReadOnlyList<string> RedirectUris, IReadOnlyDictionary<string, string>? Problems)
{
    public override string ToString() => nameof(GoogleRead);
}

/// <summary>
/// The pure rules of the Google client (decision 144): what a client id, a secret and a return address look like, how Google's client file is read and how the list of the apps is compared with the addresses the client lists. No database, no network, nothing here
/// keeps or writes a secret.
/// </summary>
public static class GoogleRules
{
    public const int MaxClientId = 200, MaxSecret = 500, MaxUris = 100, MaxUri = 300, MaxJson = 6000, MaxLines = 20000;

    /// <summary>The form field of each part, so the page and the rules say the same words.</summary>
    public const string Json = "client_json", Id = "client_id", Secret = "client_secret", Uris = "redirect_uris";

    private static bool Plain(string text, int max) => text.Length is >= 1 and <= 1000 && text.Length <= max && text.All(ch => ch > ' ' && ch != '\u007f');

    public static bool ClientIdOk(string? id) => id is not null && Plain(id, MaxClientId);

    public static bool SecretOk(string? secret) => secret is not null && Plain(secret, MaxSecret);

    /// <summary>
    /// A return address as Google takes it for a web client: absolute, <c>https</c> (<c>http</c> only for this machine), a host, no user, no fragment, no space or control character, at most 300 characters.
    /// </summary>
    public static bool UriOk(string? uri)
    {
        if (uri is null || !Plain(uri, MaxUri) || !Uri.TryCreate(uri, UriKind.Absolute, out var u) || u.UserInfo.Length > 0 || u.Fragment.Length > 0 || u.Host.Length == 0) return false;
        return u.Scheme == Uri.UriSchemeHttps || (u.Scheme == Uri.UriSchemeHttp && (u.Host is "localhost" or "127.0.0.1" or "[::1]"));
    }

    /// <summary>The addresses of the list the owner typed (one per line, empty lines and doubles left out, order kept), or null when a line is no return address or there are too many.</summary>
    public static IReadOnlyList<string>? Lines(string? text)
    {
        if (string.IsNullOrWhiteSpace(text)) return [];
        if (text.Length > MaxLines) return null;
        var list = new List<string>();
        foreach (var line in text.Split('\n').Select(l => l.Trim()).Where(l => l.Length > 0))
        {
            if (!UriOk(line)) return null;
            if (!list.Contains(line, StringComparer.Ordinal)) list.Add(line);
        }
        return list.Count <= MaxUris ? list : null;
    }

    /// <summary>
    /// Why a dropped file is not taken, as the end of the code <c>google.file_*</c> with words of its own: <c>empty</c>, <c>json</c> (no JSON), <c>desktop</c> (the file of a client for a program on a computer, Google's "installed"),
    /// <c>fields</c> (a web client without id or secret) or <c>other</c>; null when <see cref="File"/> reads it. Nothing of the file is in the answer.
    /// </summary>
    public static string? FileWhy(string text)
    {
        if (string.IsNullOrWhiteSpace(text)) return "empty";
        if (text.Length > MaxJson) return "big";
        if (File(text) is not null) return null;
        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 8 });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return "other";
            if (root.TryGetProperty("installed", out _) && !root.TryGetProperty("web", out _)) return "desktop";
            if (!root.TryGetProperty("web", out var web) || web.ValueKind != JsonValueKind.Object) return "other";
            return web.TryGetProperty("client_id", out _) && web.TryGetProperty("client_secret", out _) ? "other" : "fields";
        }
        catch (JsonException) { return "json"; }
    }

    /// <summary>
    /// Google's client file (the file one downloads for a client): an object with ONE key <c>web</c> that holds <c>client_id</c>, <c>client_secret</c> and, when there are any, <c>redirect_uris</c>. An <c>installed</c> client (a desktop app), a file with both, a missing or wrong part, too deep or too long
    /// is refused as a whole: null. The values are texts of the file, never evaluated.
    /// </summary>
    public static (string ClientId, string Secret, IReadOnlyList<string> Uris)? File(string? text)
    {
        if (string.IsNullOrWhiteSpace(text) || text.Length > MaxJson) return null;
        try
        {
            using var doc = JsonDocument.Parse(text, new JsonDocumentOptions { MaxDepth = 8, AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("web", out var web) || web.ValueKind != JsonValueKind.Object || root.EnumerateObject().Count() != 1) return null;
            if (!web.TryGetProperty("client_id", out var id) || id.ValueKind != JsonValueKind.String || !ClientIdOk(id.GetString())) return null;
            if (!web.TryGetProperty("client_secret", out var secret) || secret.ValueKind != JsonValueKind.String || !SecretOk(secret.GetString())) return null;
            var uris = new List<string>();
            if (web.TryGetProperty("redirect_uris", out var list))
            {
                if (list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > MaxUris) return null;
                foreach (var item in list.EnumerateArray())
                {
                    if (item.ValueKind != JsonValueKind.String || !UriOk(item.GetString())) return null;
                    if (!uris.Contains(item.GetString()!, StringComparer.Ordinal)) uris.Add(item.GetString()!);
                }
            }
            return (id.GetString()!, secret.GetString()!, uris);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Reads the form: the pasted file alone, or the typed id and secret (an empty secret keeps the stored one) with the typed addresses. Every wrong field is named at once (FORM-02); a file together with typed values is refused (which one counts?).
    /// </summary>
    public static GoogleRead Read(GoogleSaveInput input)
    {
        var problems = new Dictionary<string, string>(StringComparer.Ordinal);
        var json = input.ClientJson?.Trim() ?? "";
        var id = input.ClientId?.Trim() ?? "";
        var secret = input.ClientSecret?.Trim() ?? "";
        if (json.Length > 0)
        {
            if (id.Length > 0 || secret.Length > 0) problems[Json] = "google.either";
            else if (File(json) is { } file) return new GoogleRead(file.ClientId, file.Secret, file.Uris, null);
            else problems[Json] = "google.json";
            return new GoogleRead("", null, [], problems);
        }
        if (id.Length == 0) problems[Id] = "required"; else if (!ClientIdOk(id)) problems[Id] = "invalid";
        if (secret.Length > 0 && !SecretOk(secret)) problems[Secret] = "invalid";
        var uris = Lines(input.RedirectUris);
        if (uris is null) problems[Uris] = "google.uri";
        return problems.Count > 0 ? new GoogleRead("", null, [], problems) : new GoogleRead(id, secret.Length > 0 ? secret : null, uris!, null);
    }

    /// <summary>The longest code (and error) the callback passes on.</summary>
    public const int MaxCode = 2048;

    /// <summary>A state as an app of the base makes it: 43 characters base64url.</summary>
    public static bool StateOk(string? state) => state is { Length: 43 } && state.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_');

    /// <summary>A code of Google as it is passed on: 1 to <see cref="MaxCode"/> printable ASCII characters without a space. It is only ever encoded into the query of the app's address.</summary>
    public static bool CodeOk(string? code) => code is { Length: >= 1 and <= MaxCode } && code.All(c => c is > ' ' and < '\u007f');

    /// <summary>
    /// What Google came back with, read from the three parameters that count: EXACTLY one state of the right shape and EXACTLY one of a code or an error; anything doubled, missing, both or of another shape is null. Other parameters
    /// (<c>scope</c>, <c>authuser</c> and what else Google adds) are not read and not passed on. <c>Code</c> null means Google refused: whatever it said, only <c>denied</c> goes on.
    /// </summary>
    public static (string State, string? Code)? Answer(IReadOnlyList<string?> states, IReadOnlyList<string?> codes, IReadOnlyList<string?> errors)
    {
        if (states.Count != 1 || !StateOk(states[0]) || codes.Count + errors.Count != 1) return null;
        if (codes.Count == 1) return CodeOk(codes[0]) ? (states[0]!, codes[0]) : null;
        return errors[0] is { Length: >= 1 and <= MaxCode } ? (states[0]!, null) : null;
    }

    /// <summary>
    /// The address the browser is sent to: the registered origin (https; http only for this machine, checked here again) and the callback path, with only <c>state</c> and <c>code</c>, or <c>state</c> and <c>error=denied</c>. Null when the origin
    /// is none that may be gone to.
    /// </summary>
    public static string? Target(string origin, string state, string? code) =>
        ConnectRules.IssProblem(origin) is not null ? null
        : GooglePaths.Callback(origin) + "?state=" + Uri.EscapeDataString(state) + (code is null ? "&error=denied" : "&code=" + Uri.EscapeDataString(code));

    /// <summary>The hash of a state as an app sends it (decision 145): SHA-256 as 64 lower-case hex characters.</summary>
    public static bool StateHashOk(string? hash) => hash is { Length: 64 } && hash.All(c => char.IsAsciiHexDigitLower(c));

    /// <summary>
    /// The body of a registration (<c>POST /api/apps/v1/google-return</c>): a JSON object with EXACTLY the two text fields <c>origin</c> (1 to 300 characters, no space or control character) and <c>state</c> (<see cref="StateHashOk"/>),
    /// each once; anything else (more, fewer, a doubled name, another kind of value, no JSON) is null.
    /// </summary>
    public static (string Origin, string StateHash)? StartBody(ReadOnlyMemory<byte> body)
    {
        try
        {
            using var doc = JsonDocument.Parse(body, new JsonDocumentOptions { MaxDepth = 4, AllowTrailingCommas = false, CommentHandling = JsonCommentHandling.Disallow });
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            var names = root.EnumerateObject().Select(p => p.Name).ToList();
            if (names.Count != 2 || !names.Contains("origin") || !names.Contains("state")) return null;
            var (origin, state) = (root.GetProperty("origin"), root.GetProperty("state"));
            if (origin.ValueKind != JsonValueKind.String || state.ValueKind != JsonValueKind.String) return null;
            if (origin.GetString() is not { } o || !Plain(o, MaxUri) || !StateHashOk(state.GetString())) return null;
            return (o, state.GetString()!);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>Whether the stored client lists this return address (exact, as Google compares it).</summary>
    public static bool Listed(IEnumerable<string> redirectUris, string callback) => redirectUris.Contains(callback, StringComparer.Ordinal);
}
