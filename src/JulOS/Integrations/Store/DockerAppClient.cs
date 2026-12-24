using System.Text;
using System.Text.Json;
using Base.Accounts;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>A failure of a call to the docker app: a code of <see cref="StoreRules.KnownCodes"/> (its own refusal, or one of ours: <c>docker_off</c>, <c>docker_not_connected</c>, <c>docker_unreachable</c>, <c>docker_unauthorized</c>, <c>docker_bad_answer</c>). Never a key, never a text of the other server.</summary>
public sealed class DockerAppException(string code) : Exception(code)
{
    public string Code { get; } = StoreRules.Code(code);

    /// <summary>A <c>POST</c> that may have reached the docker app (no answer in time, a connection that broke, an answer that cannot be read): whatever it started may be running.</summary>
    public bool MaybeSent { get; init; }

    /// <summary>For <c>own_changes</c>: what it names (<see cref="DockerSession.ChangeLines"/>).</summary>
    public IReadOnlyList<string> Changes { get; init; } = [];

    /// <summary>For <c>invalid</c>: the names of the wrong fields (only the names, never their values or a text of the other server).</summary>
    public IReadOnlyList<string> Fields { get; init; } = [];

    /// <summary>The HTTP status of the refusal (0: no answer).</summary>
    public int Status { get; init; }
}

/// <summary>The one HTTP client of the store for another server, with the seam a test replaces to reach a stand-in (like <see cref="IssuerHttp"/>, kept apart so a stand-in of the one never answers the other).</summary>
public sealed class StoreHttp
{
    public Func<IssuerNetPolicy, HttpClient> Create { get; set; } = IssuerHttp.Guarded;
}

/// <summary>
/// The door of the docker app that JulOS's store calls (<c>/api/install/v1</c>, docs/INSTALL-CONTRACT.md of the docker app): the address is the setting <see cref="StoreSettings.DockerKey"/>, the key is the one of JulOS's connection to that app (the base's connect, the asking half,
/// scope <c>install</c>: <see cref="AppConnections"/> keeps it sealed). <see cref="OpenAsync"/> finds the connection ONCE for a service (one trip); the calls of the <see cref="DockerSession"/> go through the guarded client (no redirect, no proxy, the address is checked when
/// connecting; the local network is allowed because the owner connected the docker app by hand). The key stands in no log, no answer and no history; a refusal of the other server is shown as one of its fixed codes only.
/// </summary>
public sealed class DockerAppClient(AppConnections connections, StoreHttp http)
{
    public const string Scope = "install", Prefix = "/api/install/v1";

    /// <summary>The connection to the docker app, or a <see cref="DockerAppException"/> with the code that says why there is none (<c>docker_off</c>, <c>docker_not_connected</c>).</summary>
    public async Task<DockerSession> OpenAsync(StoreConfig config, CancellationToken ct)
    {
        if (config.DockerOrigin is not { } origin) throw new DockerAppException("docker_off");
        var c = await connections.GetAsync(origin, ct);
        return c is not null && c.Scopes.Contains(Scope) ? new DockerSession(c, config, http) : throw new DockerAppException("docker_not_connected");
    }
}

/// <summary>The calls to the docker app over one connection (see <see cref="DockerAppClient"/>).</summary>
public sealed class DockerSession(AppConnection connection, StoreConfig config, StoreHttp http)
{
    /// <summary>What the settings said when this session was opened (the inner address of JulOS, the address of the centre).</summary>
    public StoreConfig Config => config;

    /// <param name="person">The sub the person is known by (<c>/sources</c> alone): sent in <see cref="PersonSubs.Header"/>, and the docker app's refusal of that person keeps its own code.</param>
    private async Task<JsonElement> SendAsync(HttpMethod method, string path, string? json, CancellationToken ct, Guid? person = null, TimeSpan? limit = null)
    {
        using var client = http.Create(IssuerNetPolicy.For(true, config.Issuer));
        client.Timeout = limit ?? TimeSpan.FromSeconds(15);
        using var request = new HttpRequestMessage(method, connection.Base + DockerAppClient.Prefix + path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", connection.Key);
        if (person is { } sub) request.Headers.Add(PersonSubs.Header, sub.ToString("D"));
        if (json is not null) request.Content = new StringContent(json, Encoding.UTF8, "application/json");
        HttpResponseMessage response;
        try { response = await client.SendAsync(request, HttpCompletionOption.ResponseContentRead, ct); }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { throw new DockerAppException("docker_unreachable") { MaybeSent = method == HttpMethod.Post && !NeverSent(e) }; }
        using (response)
        {
            var status = (int)response.StatusCode;
            string text;
            try { text = await response.Content.ReadAsStringAsync(ct); }
            catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { throw new DockerAppException("docker_unreachable") { MaybeSent = method == HttpMethod.Post }; }
            if (status == 401 || status == 403 && person is null) throw new DockerAppException("docker_unauthorized") { Status = status };
            if (status == 204) return default;
            JsonElement root = default;
            try { if (text.Length > 0 && text.Length <= StoreRules.MaxAnswer) root = JsonDocument.Parse(text).RootElement.Clone(); }
            catch (JsonException) { if (status is >= 200 and < 300) throw new DockerAppException("docker_bad_answer") { MaybeSent = method == HttpMethod.Post }; }
            if (status is >= 200 and < 300) return root.ValueKind == JsonValueKind.Object ? root : throw new DockerAppException("docker_bad_answer") { MaybeSent = method == HttpMethod.Post };
            var error = root.ValueKind == JsonValueKind.Object && Text(root, "error") is { } code ? code : "failed";
            if (status == 403 && error is not ("person_required" or "unknown_person" or "forbidden")) error = "docker_unauthorized";          // a 403 that is not about the person is about the key
            throw new DockerAppException(error)
            {
                Status = status, Changes = error == "own_changes" ? ChangeLines(root) : [],
                Fields = error == "invalid" && root.TryGetProperty("fields", out var fields) && fields.ValueKind == JsonValueKind.Object ? [.. fields.EnumerateObject().Select(f => f.Name).Take(10)] : [],
            };
        }
    }

    /// <summary>What an <c>own_changes</c> refusal or outcome names, read tolerantly (the exact form is not fixed yet): an array of texts, or of objects with a text, under one of the likely names; at most 10 lines of 200 characters, control characters gone. Only ever shown as text, to the owner.</summary>
    internal static IReadOnlyList<string> ChangeLines(JsonElement root)
    {
        foreach (var name in new[] { "changes", "ownChanges", "details", "lines", "kept" })
        {
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty(name, out var list) || list.ValueKind != JsonValueKind.Array) continue;
            var lines = list.EnumerateArray().Select(x => x.ValueKind == JsonValueKind.String ? x.GetString() : x.ValueKind == JsonValueKind.Object ? new[] { "text", "line", "name", "key" }.Select(n => x.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null).FirstOrDefault(t => t is not null) : null)
                .Select(t => t is null ? "" : new string([.. t.Where(ch => !char.IsControl(ch))]).Trim()).Where(t => t.Length > 0).Select(t => t.Length > 200 ? t[..200] : t).Take(10).ToList();
            if (lines.Count > 0) return lines;
        }
        return [];
    }

    /// <summary>A failure before a byte of the request left: the name, the connection or the TLS handshake failed.</summary>
    private static bool NeverSent(Exception e) =>
        e is HttpRequestException { HttpRequestError: HttpRequestError.NameResolutionError or HttpRequestError.ConnectionError or HttpRequestError.SecureConnectionError };

    // ---- the calls ----

    public async Task<DockerCatalog> AppsAsync(CancellationToken ct)
    {
        var root = await SendAsync(HttpMethod.Get, "/apps", null, ct);
        if (!root.TryGetProperty("apps", out var list) || list.ValueKind != JsonValueKind.Array) throw new DockerAppException("docker_bad_answer");
        var keeps = Bool(root, "renewKeeps");          // at the top, beside "apps": a word inside an app counts for nothing
        var apps = list.EnumerateArray().Where(a => a.ValueKind == JsonValueKind.Object && StoreRules.AppOk(Text(a, "id"))).Select(x => App(x) with { RenewKeeps = keeps }).ToList();          // one word for the whole answer, read at every call (nothing of it is remembered)
        return new DockerCatalog(apps, Text(root, "state") ?? "", Bool(root, "caddyConnected"), Bool(root, "databaseConfigured"));
    }

    private static DockerApp App(JsonElement a)
    {
        var id = Text(a, "id")!;
        return new DockerApp(id, StoreRules.NameOf(Text(a, "label"), id), Text(a, "version"), Bool(a, "installed"), Bool(a, "database"), Text(a, "reach") is StoreRules.Internet ? StoreRules.Internet : StoreRules.Home, Bool(a, "protected"), Int(a, "exceptionCount"), Text(a, "blocked"), OptBool(a, "system"), Summary(a), Symbol(a), Bool(a, "leftover"), HubScopes(a), StoreRules.AddressHost(Text(a, "address")), Bool(a, "foreign"),
            StoreRules.IconOk(id, Text(a, "iconUrl")), Shots(id, a), StoreRules.CategoryOf(Text(a, "category")), StoreRules.HomepageOf(Text(a, "homepage")), StoreRules.PathOf(Text(a, "path")), Bool(a, "dockerAccess"), RunningOf(a), About(a)) { Labels = LabelsOf(a) };
    }

    /// <summary>The optional <c>labels</c> <c>{"de","en"}</c> (the name per language, decision 239 of the docker app): each 1 to 60 characters without control characters, else none.</summary>
    public static AppSummary? LabelsOf(JsonElement a)
    {
        if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("labels", out var l) || l.ValueKind != JsonValueKind.Object) return null;
        string? In(string language) => Text(l, language)?.Trim() is { Length: >= 1 and <= 60 } t && !t.Any(ch => char.IsControl(ch) || char.GetUnicodeCategory(ch) == System.Globalization.UnicodeCategory.Format) ? t : null;
        var (de, en) = (In("de"), In("en"));
        return de is null && en is null ? null : new AppSummary(de, en);
    }

    /// <summary>The optional facts of an entry beyond the list (<see cref="AppAbout"/>, decision 149): each read on its own, bounded and cleaned; null when none is there.</summary>
    internal static AppAbout? About(JsonElement a)
    {
        var about = new AppAbout(
            RunningOf(a), StoreRules.SourceOf(Text(a, "source")), StoreRules.HomepageOf(Text(a, "sourceUrl")),
            Words(a, "description", StoreRules.MaxDescription), Features(a), Words(a, "releaseNotes", StoreRules.MaxNotes),
            StoreRules.DayOf(Text(a, "addedAt")), StoreRules.DayOf(Text(a, "updatedAt")));
        return about == new AppAbout() ? null : about;
    }

    /// <summary>A text of an entry: a string, or <c>{"de","en"}</c>; control characters go (line breaks stay), a longer one is cut at <paramref name="max"/>; nothing left is null.</summary>
    private static AppSummary? Words(JsonElement a, string name, int max) =>
        a.ValueKind == JsonValueKind.Object && a.TryGetProperty(name, out var v) ? Words(v, max) : null;

    private static AppSummary? Words(JsonElement v, int max)
    {
        static string? Clean(JsonElement e, int max) => e.ValueKind == JsonValueKind.String ? StoreRules.Prose(e.GetString(), max) : null;
        var (de, en) = v.ValueKind == JsonValueKind.Object
            ? (v.TryGetProperty("de", out var d) ? Clean(d, max) : null, v.TryGetProperty("en", out var e) ? Clean(e, max) : null)
            : (null, Clean(v, max));
        return de is null && en is null ? null : new AppSummary(de, en);
    }

    /// <summary>The optional <c>features</c>: an array of texts (each a string or <c>{"de","en"}</c>), at most <see cref="StoreRules.MaxFeatures"/>; an item that does not pass is left out.</summary>
    private static IReadOnlyList<AppSummary>? Features(JsonElement a)
    {
        if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("features", out var list) || list.ValueKind != JsonValueKind.Array) return null;
        List<AppSummary> found = [.. list.EnumerateArray().Select(x => Words(x, StoreRules.MaxFeature)).OfType<AppSummary>().Take(StoreRules.MaxFeatures)];
        return found.Count == 0 ? null : found;
    }

    /// <summary>The optional <c>screenshots</c>: at most <see cref="StoreRules.MaxShots"/> items, each an object whose <c>url</c> is the door's own address of this app's screenshot (<see cref="StoreRules.ShotIndex"/>); the caption is text of 1 to 200 characters or none. An item that does not pass is left out, once each number. Never a failure.</summary>
    internal static IReadOnlyList<AppShot> Shots(string app, JsonElement a)
    {
        if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("screenshots", out var list) || list.ValueKind != JsonValueKind.Array) return [];
        return [.. list.EnumerateArray().Take(StoreRules.MaxShots).Where(x => x.ValueKind == JsonValueKind.Object).Select(x => (N: StoreRules.ShotIndex(app, Text(x, "url")), Caption: StoreRules.CaptionOf(Text(x, "caption"))))
            .Where(x => x.N is not null).GroupBy(x => x.N).Select(g => new AppShot(g.Key!.Value, g.First().Caption))];
    }

    /// <summary>The optional <c>runningVersion</c> of an installed app (the tag that runs, docker app decision 189): text of 1 to 64 characters of the form a version tag has, else null. It says what runs; the list of updates compares it with <c>version</c> and never guesses when it is missing.</summary>
    internal static string? RunningOf(JsonElement a) => Text(a, "runningVersion") is { Length: >= 1 and <= 64 } v && v.All(ch => char.IsAsciiLetterOrDigit(ch) || ch is '.' or '-' or '_' or '+') ? v : null;

    /// <summary>The optional <c>summary</c> <c>{"de","en"}</c>: a language that is not a string of 1 to 120 characters counts as missing; none left gives null (never a failure).</summary>
    internal static AppSummary? Summary(JsonElement a)
    {
        if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("summary", out var s) || s.ValueKind != JsonValueKind.Object) return null;
        var (de, en) = (Sentence(s, "de"), Sentence(s, "en"));
        return de is null && en is null ? null : new AppSummary(de, en);
    }

    private static string? Sentence(JsonElement s, string name) => Text(s, name)?.Trim() is { Length: >= 1 and <= 120 } t ? t : null;

    /// <summary>The optional <c>symbol</c> (a kit icon name, <c>^[a-z][a-z0-9-]{0,31}$</c>); anything else is null. It may be unknown to the sprite: the page falls back then.</summary>
    internal static string? Symbol(JsonElement a) => Text(a, "symbol") is { } t && StoreRules.SymbolOk(t) ? t : null;

    /// <summary>
    /// The optional <c>hubScopes</c>: an array of 0 to 8 names, each <c>^[a-z]{2,20}$</c>. Not an array, or more than <see cref="StoreRules.MaxHubScopes"/>: none at all; an item that is not a string of that form is left out (once each). Never a failure: the list only says what the
    /// app WANTS, what it gets is decided by <see cref="StoreRules.RightsFor"/>.
    /// </summary>
    public static IReadOnlyList<string> HubScopes(JsonElement a)
    {
        if (a.ValueKind != JsonValueKind.Object || !a.TryGetProperty("hubScopes", out var list) || list.ValueKind != JsonValueKind.Array || list.GetArrayLength() > StoreRules.MaxHubScopes) return [];
        return [.. list.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()).OfType<string>().Where(StoreRules.ScopeOk).Distinct()];
    }

    // ---- the sources of apps (decision 156): each call names the person it is for, and the docker app asks for the right the page of its sources asks ----

    /// <summary>A fetch reads a whole repository (the docker app gives it 90 seconds).</summary>
    private static readonly TimeSpan FetchLimit = TimeSpan.FromSeconds(100);

    /// <summary>The sources. A docker app without this door (404) throws <c>no_sources_door</c>.</summary>
    public async Task<IReadOnlyList<StoreSource>> SourcesAsync(Guid person, CancellationToken ct)
    {
        JsonElement root;
        try { root = await SendAsync(HttpMethod.Get, "/sources", null, ct, person); }
        catch (DockerAppException e) when (e.Status == 404) { throw new DockerAppException("no_sources_door") { Status = 404 }; }
        if (!root.TryGetProperty("sources", out var list) || list.ValueKind != JsonValueKind.Array) throw new DockerAppException("docker_bad_answer");
        return [.. list.EnumerateArray().Select(Source).OfType<StoreSource>().Take(StoreRules.MaxSources)];
    }

    private static StoreSource? Source(JsonElement s) =>
        Guid.TryParse(Text(s, "id"), out var id)
            ? new StoreSource(id, StoreRules.SourceNameOf(Text(s, "name")), StoreRules.Line(Text(s, "url"), StoreRules.MaxSourceAddress), Text(s, "state") == "error", Math.Clamp(Int(s, "listed"), 0, 9999))
            : null;

    /// <summary>Adds a source; the docker app fetches it at once and answers it. The token (of a private one) goes into this one body and nowhere else.</summary>
    public async Task<StoreSource> AddSourceAsync(Guid person, SourceInput source, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))          // no reflection JSON
        {
            w.WriteStartObject();
            w.WriteString("name", source.Name);
            w.WriteString("url", source.Url);
            if (source.Branch is not null) w.WriteString("branch", source.Branch);
            if (source.Folder is not null) w.WriteString("folder", source.Folder);
            if (source.Token is not null) w.WriteString("token", source.Token);
            w.WriteEndObject();
        }
        var answer = await SendAsync(HttpMethod.Post, "/sources", Encoding.UTF8.GetString(ms.ToArray()), ct, person, FetchLimit);
        return Source(answer) ?? throw new DockerAppException("docker_bad_answer") { MaybeSent = true };
    }

    /// <summary>Reads a source anew; true when it could be read.</summary>
    public async Task<bool> FetchSourceAsync(Guid person, Guid id, CancellationToken ct) =>
        Text(await SendAsync(HttpMethod.Post, "/sources/" + id.ToString("D") + "/fetch", null, ct, person, FetchLimit), "state") == "ok";

    /// <summary>Removes a source. Without <paramref name="confirm"/> the docker app refuses with <c>confirm_needed</c> when apps were installed from it.</summary>
    public async Task RemoveSourceAsync(Guid person, Guid id, bool confirm, CancellationToken ct) =>
        await SendAsync(HttpMethod.Delete, "/sources/" + id.ToString("D"), confirm ? "{\"confirm\":true}" : null, ct, person);

    public async Task<DockerProposal> ProposalAsync(string app, CancellationToken ct)
    {
        var root = await SendAsync(HttpMethod.Get, "/proposal/" + Uri.EscapeDataString(app), null, ct);
        return Text(root, "host") is { } host && StoreRules.HostOk(host)
            ? new DockerProposal(host, Text(root, "label") ?? app, Text(root, "domain") ?? "", Text(root, "reach") is StoreRules.Internet ? StoreRules.Internet : StoreRules.Home, Bool(root, "protected"))
            : throw new DockerAppException("docker_bad_answer");
    }

    /// <summary>Starts an install, a reinstall, (with a link) the first one or a connect (<c>connect: true</c>); gives the id of the job.</summary>
    public async Task<string> StartAsync(DockerStart start, CancellationToken ct)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))          // no reflection JSON
        {
            w.WriteStartObject();
            w.WriteString("app", start.App);
            if (start.Host is not null) w.WriteString("host", start.Host);
            if (start.Reach is not null) w.WriteString("reach", start.Reach);
            if (start.Protected is { } p) w.WriteBoolean("protected", p);
            if (start.HubLink is { } link)
            {
                w.WriteStartObject("hubLink");
                w.WriteString("hub", link.Hub);
                w.WriteString("code", link.Code);
                if (link.HubInner is not null) w.WriteString("hubInner", link.HubInner);
                w.WriteEndObject();
            }
            if (start.Replace) w.WriteBoolean("replace", true);
            if (start.Connect) w.WriteBoolean("connect", true);
            w.WriteEndObject();
        }
        var answer = await SendAsync(HttpMethod.Post, "/installs", Encoding.UTF8.GetString(ms.ToArray()), ct);
        return Text(answer, "id") is { Length: > 0 and <= 80 } job ? job : throw new DockerAppException("docker_bad_answer") { MaybeSent = true };
    }

    /// <summary>Starts an uninstall. <paramref name="deleteData"/> false sends the app and nothing else (the data stays); true adds <c>"deleteData": true</c> (the docker app removes the volumes after a copy kept 7 days, and the database).</summary>
    public async Task<string> UninstallAsync(string app, bool deleteData, CancellationToken ct) =>
        Id(await SendAsync(HttpMethod.Post, "/uninstalls", $"{{\"app\":{JsonSerializer.Serialize(app)}{(deleteData ? ",\"deleteData\":true" : "")}}}", ct));

    /// <summary>
    /// One image of an app's entry from the docker app's door (<paramref name="path"/> is <see cref="StoreRules.IconDoor"/> or <see cref="StoreRules.ShotDoor"/>, made by JulOS, never taken from the entry): the same key as every call, <c>If-None-Match</c> when the caller holds an ETag. The body is read in pieces and
    /// stops at <see cref="StoreRules.MaxImageBytes"/> (a longer one is refused, a declared length over the cap before a byte is read), its type is judged by its first bytes (<see cref="StoreRules.ImageType"/>: png, webp or jpeg, never the header, never svg). Gives the image, <c>null</c> for a 304 (the caller's copy stands), or a <see cref="DockerAppException"/>
    /// (<c>not_found</c> for a missing image, <c>docker_bad_answer</c> for one that does not pass the checks).
    /// </summary>
    public async Task<DockerImage?> ImageAsync(string path, string? ifNoneMatch, CancellationToken ct)
    {
        using var client = http.Create(IssuerNetPolicy.For(true, config.Issuer));
        client.Timeout = TimeSpan.FromSeconds(15);
        using var request = new HttpRequestMessage(HttpMethod.Get, connection.Base + DockerAppClient.Prefix + path);
        request.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", connection.Key);
        if (ifNoneMatch is { Length: > 0 and <= 200 } && ifNoneMatch.All(ch => ch is >= ' ' and < '\u007f')) request.Headers.TryAddWithoutValidation("If-None-Match", ifNoneMatch);
        try
        {
            using var response = await client.SendAsync(request, HttpCompletionOption.ResponseHeadersRead, ct);
            var status = (int)response.StatusCode;
            if (status == 304) return null;
            if (status is 401 or 403) throw new DockerAppException("docker_unauthorized");
            if (status == 404) throw new DockerAppException("not_found");
            if (status != 200) throw new DockerAppException("docker_bad_answer");
            if (response.Content.Headers.ContentLength is { } declared && declared > StoreRules.MaxImageBytes) throw new DockerAppException("docker_bad_answer");
            await using var stream = await response.Content.ReadAsStreamAsync(ct);
            using var ms = new MemoryStream();
            var buffer = new byte[16 * 1024];
            int n;
            while ((n = await stream.ReadAsync(buffer, ct)) > 0)
            {
                if (ms.Length + n > StoreRules.MaxImageBytes) throw new DockerAppException("docker_bad_answer");
                ms.Write(buffer, 0, n);
            }
            var bytes = ms.ToArray();
            var type = StoreRules.ImageType(bytes);
            if (type is null) throw new DockerAppException("docker_bad_answer");
            var etag = response.Headers.ETag?.ToString();
            return new DockerImage(bytes, type, etag is { Length: > 0 and <= 200 } ? etag : null);
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or IOException) { throw new DockerAppException("docker_unreachable"); }
    }

    public async Task<DockerJob> JobAsync(string id, CancellationToken ct)
    {
        var root = await SendAsync(HttpMethod.Get, "/installs/" + Uri.EscapeDataString(id), null, ct);
        var steps = root.TryGetProperty("steps", out var s) && s.ValueKind == JsonValueKind.Array
            ? s.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.Object && Text(x, "key") is not null).Select(x => new DockerStep(Text(x, "key")!, StepState(x), Text(x, "detail"))).ToList() : [];
        var warnings = root.TryGetProperty("warnings", out var w) && w.ValueKind == JsonValueKind.Array ? w.EnumerateArray().Where(x => x.ValueKind == JsonValueKind.String).Select(x => x.GetString()!).Take(20).ToList() : [];
        DockerQuestion? question = root.TryGetProperty("question", out var q) && q.ValueKind == JsonValueKind.Object && Text(q, "key") is { } key ? new DockerQuestion(key, Text(q, "host"), Text(q, "label")) : null;
        return new DockerJob(id, Text(root, "kind") ?? "", Text(root, "app") ?? "", Bool(root, "replace"), steps, Text(root, "outcome"), Text(root, "address"), Text(root, "addressState"), warnings, question, Text(root, "answerHref"), Text(root, "outcome") == "own_changes" ? ChangeLines(root) : StoreRules.KeptOf(root),
            root.TryGetProperty("percent", out var share) && share.ValueKind == JsonValueKind.Number && share.TryGetDouble(out var said) && said is >= 0 and <= 100 ? (int)said : null, ReasonOf(root));
    }

    /// <summary>The optional <c>reason</c> <c>{"de","en"}</c> of a job (decision 240 of the docker app): each language through <see cref="StoreRules.ReasonText"/>, none left is none.</summary>
    public static AppSummary? ReasonOf(JsonElement job)
    {
        if (job.ValueKind != JsonValueKind.Object || !job.TryGetProperty("reason", out var r) || r.ValueKind != JsonValueKind.Object) return null;
        string? In(string language) => r.TryGetProperty(language, out var v) && v.ValueKind == JsonValueKind.String ? StoreRules.ReasonText(v.GetString()) : null;
        var (de, en) = (In("de"), In("en"));
        return de is null && en is null ? null : new AppSummary(de, en);
    }

    // ---- reading an answer: a missing or odd member is "not there", never a throw of the reader ----

    private static string Id(JsonElement root) => Text(root, "id") is { Length: > 0 and <= 80 } id ? id : throw new DockerAppException("docker_bad_answer");

    private static string? Text(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String && v.GetString() is { Length: <= 500 } s ? s : null;

    private static bool Bool(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.True;

    /// <summary>A bool that may be missing (null): an older docker app does not send it.</summary>
    private static bool? OptBool(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.ValueKind == JsonValueKind.True : null;

    private static int Int(JsonElement e, string name) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n) ? n : 0;

    /// <summary>The state of a step: the docker app writes the enum of its record (<c>0</c> wait, <c>1</c> run, <c>2</c> done, <c>3</c> failed, <c>4</c> skipped) unless it names it; both are read.</summary>
    private static string StepState(JsonElement step)
    {
        if (!step.TryGetProperty("state", out var v)) return "wait";
        if (v.ValueKind == JsonValueKind.Number && v.TryGetInt32(out var n)) return n switch { 1 => "run", 2 => "done", 3 => "failed", 4 => "skipped", _ => "wait" };
        return v.ValueKind == JsonValueKind.String && v.GetString()?.ToLowerInvariant() is "wait" or "run" or "done" or "failed" or "skipped" ? v.GetString()!.ToLowerInvariant() : "wait";
    }
}
