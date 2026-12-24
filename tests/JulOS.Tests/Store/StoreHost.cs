using System.Net;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Data;
using Base.Service;
using JulOS.Store;
using JulOS.Tests.Import;
using JulOS.Tests.Links;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace JulOS.Tests.Store;

/// <summary>
/// The docker app as the store sees it: an in-memory stand-in for <c>/api/install/v1</c> that follows the contract of the docker app (docs/INSTALL-CONTRACT.md there): the Bearer key, <c>GET /apps</c>, <c>GET /proposal/{app}</c> (a refusal when Caddy is not
/// connected), <c>POST /installs</c> (with the link to the hub; with <c>connect: true</c> a job of kind <c>connect</c> with the steps link, restart, address: for an app that runs, never for docker-app and caddy, never together with <c>replace</c>), <c>GET /installs/{id}</c> (steps as the enum numbers the real one writes, the question and the answer address), <c>POST /uninstalls</c>. Errors are <c>{"error": code}</c>. It records every request, so a test sees
/// what JulOS sent, and never leaves the process. Every address, key and code is made up (SEC-06).
/// </summary>
internal sealed class FakeDockerApp : HttpMessageHandler
{
    public const string Key = "cak_throwaway-docker-key-0001";

    public sealed record Seen(HttpMethod Method, string Path, JsonElement Body, string? Bearer);
    public sealed class Job(string id, string kind, string app, bool replace)
    {
        public string Id { get; } = id;
        public string Kind { get; } = kind;
        public string App { get; } = app;
        public bool Replace { get; } = replace;
        public string? Outcome { get; set; }
        public string? Question { get; set; }
        public string? Address { get; set; }
        public string[] Warnings { get; set; } = [];
        /// <summary>What an uninstall left behind (<c>kept</c>), as the docker app may send it: the value goes out as it is.</summary>
        public object? Kept { get; set; }
        public string? Detail { get; set; }
        /// <summary>How far the docker app says the job is (<c>percent</c>); null: it says none.</summary>
        public int? Percent { get; set; }
        /// <summary>The job's <c>reason</c>, as the docker app may send it: the value goes out as it is; null sends none.</summary>
        public object? Reason { get; set; }
        public string AddressState { get; set; } = "active";
        /// <summary>A connect whose stack has an address already: the step <c>address</c> ends as <c>skipped</c> (state 4, the new state of the docker app 0.2.1-dev.12).</summary>
        public bool AddressSkipped { get; set; }
    }

    public sealed class Source(string name, string url)
    {
        public Guid Id { get; } = Guid.NewGuid();
        public string Name { get; } = name;
        public string Url { get; } = url;
        public string State { get; set; } = "ok";
        public int Listed { get; set; } = 2;
        /// <summary>Apps were installed from it: a remove without the confirm is refused.</summary>
        public bool InUse { get; set; }
    }

    /// <summary>The sources behind <c>/sources</c> (contract, decision 237); <see cref="SourceDoor"/> false is an older docker app without the door (404).</summary>
    public List<Source> Sources { get; } = [];
    public bool SourceDoor { get; set; } = true;
    /// <summary>What the check of the person says (<c>person_required</c>, <c>unknown_person</c>, <c>forbidden</c>), with a 403; null lets them pass.</summary>
    public string? RefusePerson { get; set; }
    /// <summary>A refusal of <c>POST /sources</c>: its code, and for <c>invalid</c> the wrong fields.</summary>
    public (string Code, string[] Fields)? RefuseSource { get; set; }
    /// <summary>The state a new source has after its first fetch.</summary>
    public string NewSourceState { get; set; } = "ok";
    /// <summary>Every call of the door with the value of the header <c>X-JulOS-Person</c>.</summary>
    public List<(HttpMethod Method, string Path, string? Person)> SourceCalls { get; } = [];

    public List<Seen> Requests { get; } = [];
    public Dictionary<string, Job> Jobs { get; } = [];
    public bool CaddyConnected { get; set; } = true;
    /// <summary>What the list says at its top beside "apps" (<c>renewKeeps</c>): true by default; null sends no such field, any other value goes out as it is.</summary>
    public object? RenewKeeps { get; set; } = true;
    /// <summary>What a refusal of an order names (<c>changes</c>), sent beside its code.</summary>
    public object? RefusedChanges { get; set; }
    public bool Reachable { get; set; } = true;
    public string? RefuseStart { get; set; }
    /// <summary>A refusal for one app alone, by its id.</summary>
    public Dictionary<string, string> RefuseStartOf { get; } = [];
    public string? RefuseUninstall { get; set; }
    /// <summary>Called when a <c>POST /uninstalls</c> arrives (a test looks at what JulOS has done until then).</summary>
    public Action? OnUninstall { get; set; }
    /// <summary>Called when a <c>POST /installs</c> arrives, before it is answered.</summary>
    public Func<Task>? OnInstall { get; set; }
    public string AcceptedKey { get; set; } = Key;
    public HashSet<string> Installed { get; } = [];
    /// <summary>The ids the catalog marks as system apps; <see cref="SendSystemField"/> false is an older docker app that sends no <c>system</c> at all.</summary>
    public HashSet<string> SystemApps { get; } = [];
    public bool SendSystemField { get; set; } = true;
    /// <summary>The address (an https origin) an installed stack has of its own: sent as <c>address</c> in the list, for an installed app only.</summary>
    public Dictionary<string, string> Addresses { get; } = [];
    /// <summary>The host Caddy proposes for an app when it is not the plain <c>&lt;id&gt;.example.com</c> (the docker app dedupes a taken name: <c>ai-2</c>).</summary>
    public Dictionary<string, string> ProposalHosts { get; } = [];

    /// <summary>The catalog: id, label, version, whether it needs a database, whether Caddy's default is "internet", the number of exceptions it names and a fixed reason that blocks it.</summary>
    public List<(string Id, string Label, string Version, bool Database, string Reach, int Exceptions, string? Blocked)> Catalog { get; } =
    [
        ("todo", "Todo", "1.3.1", false, "home", 0, null),
        ("notes", "Notes", "0.4.0", true, "internet", 2, null),
        ("old", "Old thing", "0.1.0", false, "home", 0, "vetoed"),
    ];

    /// <summary>Extra members of an app of the catalog by id (<c>summary</c>, <c>symbol</c>, <c>leftover</c>, <c>hubScopes</c>, as the docker app may send them: the value goes out as it is, so a test can send a wrong one).</summary>
    public Dictionary<string, Dictionary<string, object?>> Extras { get; } = [];

    /// <summary>Apps the docker app has no address to propose for (no web page): <c>GET /proposal/{id}</c> answers 409 <c>no_page</c>.</summary>
    public HashSet<string> NoPage { get; } = [];

    /// <summary>One image behind the doors <c>GET /apps/{id}/icon</c> and <c>GET /apps/{id}/screenshots/{n}</c>: the body, the ETag it carries and the type the header claims (a test sends a wrong one; JulOS judges by the bytes).</summary>
    public sealed record Image(byte[] Body, string ETag, string Type = "image/png");

    /// <summary>The images by their path under <c>/api/install/v1</c> (<c>/apps/todo/icon</c>); no entry is a 404. Every GET of one is recorded with its <c>If-None-Match</c> in <see cref="ImageAsked"/>.</summary>
    public Dictionary<string, Image> Images { get; } = [];
    public List<(string Path, string? IfNoneMatch, string? Bearer)> ImageAsked { get; } = [];
    /// <summary>Sent as the length of the body of an image when set (a declared size a test says is too large).</summary>
    public long? ImageDeclaredLength { get; set; }

    /// <summary>The first bytes of a real png plus some body: what JulOS accepts as a png.</summary>
    public static byte[] Png(int length = 64) { var b = new byte[length]; new byte[] { 0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A }.CopyTo(b, 0); return b; }

    private Dictionary<string, object?> AppJson((string Id, string Label, string Version, bool Database, string Reach, int Exceptions, string? Blocked) a)
    {
        var o = new Dictionary<string, object?> { ["id"] = a.Id, ["label"] = a.Label, ["version"] = a.Version, ["installed"] = Installed.Contains(a.Id), ["database"] = a.Database, ["reach"] = a.Reach, ["protected"] = false, ["exceptionCount"] = a.Exceptions, ["blocked"] = a.Blocked };
        if (SendSystemField) o["system"] = SystemApps.Contains(a.Id);
        if (Installed.Contains(a.Id) && Addresses.TryGetValue(a.Id, out var address)) o["address"] = address;          // docker app 0.2.1-dev.13: an https origin of an installed stack with a route, absent otherwise
        if (Extras.TryGetValue(a.Id, out var extra)) foreach (var (k, v) in extra) o[k] = v;
        return o;
    }

    private static HttpResponseMessage Json(HttpStatusCode status, object body) =>
        new(status) { Content = new StringContent(JsonSerializer.Serialize(body), Encoding.UTF8, "application/json") };

    private static HttpResponseMessage Error(HttpStatusCode status, string code) => Json(status, new { error = code, message = "A text of the other server that never reaches a page." });

    protected override async Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        var text = request.Content is null ? "" : await request.Content.ReadAsStringAsync(ct);
        var body = text.Length == 0 ? default : JsonDocument.Parse(text).RootElement.Clone();
        var bearer = request.Headers.Authorization?.Parameter;
        Requests.Add(new Seen(request.Method, request.RequestUri!.AbsolutePath, body, bearer));
        if (!Reachable) throw new HttpRequestException(HttpRequestError.ConnectionError, "down");
        if (bearer != AcceptedKey) return Error(HttpStatusCode.Unauthorized, "unauthorized");
        var path = request.RequestUri.AbsolutePath;
        if (!path.StartsWith("/api/install/v1/", StringComparison.Ordinal)) return Error(HttpStatusCode.NotFound, "not_found");
        path = path["/api/install/v1".Length..];

        if (path == "/sources" || path.StartsWith("/sources/", StringComparison.Ordinal))
        {
            var person = request.Headers.TryGetValues("X-JulOS-Person", out var named) ? named.Single() : null;
            SourceCalls.Add((request.Method, path, person));
            if (!SourceDoor) return new HttpResponseMessage(HttpStatusCode.NotFound);
            if (RefusePerson is { } no) return Error(HttpStatusCode.Forbidden, no);
            object Row(Source x) => new { id = x.Id, name = x.Name, url = x.Url, branch = "main", folder = "", authed = false, state = x.State, lastError = x.State == "error" ? "fetch: not_found" : null, listed = x.Listed, entries = x.Listed };
            if (request.Method == HttpMethod.Get && path == "/sources") return Json(HttpStatusCode.OK, new { sources = Sources.Select(Row).ToList(), entries = Array.Empty<object>() });
            if (request.Method == HttpMethod.Post && path == "/sources")
            {
                if (RefuseSource is { } r)
                    return Json(r.Code is "invalid" or "source_address_not_allowed" ? HttpStatusCode.BadRequest : HttpStatusCode.Conflict,
                        new { error = r.Code, message = "A text of the other server that never reaches a page.", fields = r.Fields.ToDictionary(f => f, _ => "invalid") });
                var added = new Source(body.GetProperty("name").GetString()!, body.GetProperty("url").GetString()!) { State = NewSourceState };
                Sources.Add(added);
                return Json(HttpStatusCode.OK, Row(added));
            }
            var parts = path.Split('/', StringSplitOptions.RemoveEmptyEntries);
            var source = Sources.FirstOrDefault(x => parts.Length > 1 && x.Id.ToString("D") == parts[1]);
            if (source is null) return Error(HttpStatusCode.NotFound, "not_found");
            if (request.Method == HttpMethod.Post) return Json(HttpStatusCode.OK, new { id = source.Id, state = source.State, error = (string?)null, files = source.Listed, listed = source.Listed });
            if (source.InUse && !(body.ValueKind == JsonValueKind.Object && body.TryGetProperty("confirm", out var yes) && yes.ValueKind == JsonValueKind.True)) return Error(HttpStatusCode.Conflict, "confirm_needed");
            Sources.Remove(source);
            return new HttpResponseMessage(HttpStatusCode.NoContent);
        }

        if (request.Method == HttpMethod.Get && path.StartsWith("/apps/", StringComparison.Ordinal))
        {
            var inm = request.Headers.IfNoneMatch.FirstOrDefault()?.ToString();
            ImageAsked.Add((path, inm, bearer));
            if (!Images.TryGetValue(path, out var image)) return Error(HttpStatusCode.NotFound, "not_found");
            if (inm is not null && inm == image.ETag) { var notModified = new HttpResponseMessage(HttpStatusCode.NotModified); notModified.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(image.ETag); return notModified; }
            var ok = new HttpResponseMessage(HttpStatusCode.OK) { Content = new ByteArrayContent(image.Body) };
            ok.Content.Headers.ContentType = new System.Net.Http.Headers.MediaTypeHeaderValue(image.Type);
            if (ImageDeclaredLength is { } len) ok.Content.Headers.ContentLength = len;
            ok.Headers.ETag = new System.Net.Http.Headers.EntityTagHeaderValue(image.ETag);
            return ok;
        }
        if (request.Method == HttpMethod.Get && path == "/apps")
        {
            var list = new Dictionary<string, object?> { ["apps"] = Catalog.Select(a => AppJson(a)).ToList(), ["state"] = "ok", ["caddyConnected"] = CaddyConnected, ["databaseConfigured"] = true };
            if (RenewKeeps is not null) list["renewKeeps"] = RenewKeeps;
            return Json(HttpStatusCode.OK, list);
        }
        if (request.Method == HttpMethod.Get && path.StartsWith("/proposal/", StringComparison.Ordinal))
        {
            var app = Catalog.FirstOrDefault(a => a.Id == path["/proposal/".Length..]);
            if (app.Id is null) return Error(HttpStatusCode.NotFound, "not_found");
            if (NoPage.Contains(app.Id)) return Error(HttpStatusCode.Conflict, "no_page");
            if (!CaddyConnected) return Error(HttpStatusCode.Conflict, "caddy_not_connected");
            return Json(HttpStatusCode.OK, new { host = ProposalHosts.GetValueOrDefault(app.Id) ?? app.Id + ".example.com", label = app.Label, domain = "example.com", reach = app.Reach, @protected = false });
        }
        if (request.Method == HttpMethod.Post && path == "/installs")
        {
            if (OnInstall is { } hook) await hook();
            if (RefuseStart is { } code) return RefusedChanges is null ? Error(HttpStatusCode.Conflict, code) : Json(HttpStatusCode.Conflict, new { error = code, changes = RefusedChanges });
            var id = body.GetProperty("app").GetString()!;
            if (RefuseStartOf.TryGetValue(id, out var refused)) return Error(HttpStatusCode.Conflict, refused);
            // the docker app: a missing host, null and "" all mean no host; a foreign entry takes no hubLink (invalid)
            if (Extras.TryGetValue(id, out var ex) && ex.TryGetValue("foreign", out var fv) && fv is true && body.TryGetProperty("hubLink", out var hl) && hl.ValueKind != JsonValueKind.Null) return Error(HttpStatusCode.Conflict, "invalid");
            var replace = body.TryGetProperty("replace", out var r) && r.GetBoolean();
            var connect = body.TryGetProperty("connect", out var cn) && cn.GetBoolean();
            if (connect && (replace || id is "docker-app" or "caddy")) return Error(HttpStatusCode.Conflict, replace ? "invalid" : "protected");
            if (connect && !Installed.Contains(id)) return Error(HttpStatusCode.Conflict, "not_installed");
            var job = new Job(Guid.NewGuid().ToString("N"), connect ? "connect" : replace ? "reinstall" : "install", id, replace);
            Jobs[job.Id] = job;
            return Json(HttpStatusCode.OK, new { id = job.Id });
        }
        if (request.Method == HttpMethod.Post && path == "/uninstalls")
        {
            OnUninstall?.Invoke();
            if (RefuseUninstall is { } code) return Error(HttpStatusCode.Conflict, code);
            var job = new Job(Guid.NewGuid().ToString("N"), "uninstall", body.GetProperty("app").GetString()!, false);
            Jobs[job.Id] = job;
            return Json(HttpStatusCode.OK, new { id = job.Id });
        }
        if (request.Method == HttpMethod.Get && path.StartsWith("/installs/", StringComparison.Ordinal))
        {
            if (!Jobs.TryGetValue(path["/installs/".Length..], out var job)) return Error(HttpStatusCode.NotFound, "not_found");
            var done = job.Outcome is not null;
            return Json(HttpStatusCode.OK, new
            {
                id = job.Id, kind = job.Kind, app = job.App, replace = job.Replace,
                steps = job.Kind == "connect"
                    ? new[] { new { key = "link", state = done ? 2 : 1, detail = job.Detail ?? "" }, new { key = "restart", state = done ? 2 : 0, detail = "" }, new { key = "address", state = done ? (job.AddressSkipped ? 4 : 2) : 0, detail = "" } }
                    : new[] { new { key = "catalog", state = 2, detail = "" }, new { key = "stack", state = done ? 2 : 1, detail = job.Detail ?? "" }, new { key = "link", state = done ? 2 : 0, detail = "" } },
                percent = job.Percent, outcome = job.Outcome, reason = job.Reason, address = job.Address, addressState = job.Address is null ? null : job.AddressState, kept = job.Kept ?? Array.Empty<string>(), warnings = job.Warnings,
                question = job.Question is null ? null : new { key = job.Question, host = "x.example.com", label = "X" },
                answerHref = job.Question is null ? null : "/installs/" + job.Id + "/answer",
            });
        }
        return Error(HttpStatusCode.NotFound, "not_found");
    }
}

/// <summary>The running apps as the store reads them: <c>GET {origin}/api/about</c> answers what a test put under the origin's host (no entry: 404, the app does not answer), and every call is recorded. Nothing leaves the process.</summary>
internal sealed class FakeApps : HttpMessageHandler
{
    public Dictionary<string, (HttpStatusCode Status, string Body)> Abouts { get; } = [];
    /// <summary>What <c>GET /api</c> of an app answers (the roles a foreign app declares, decision 129), by host; no entry: the app does not answer.</summary>
    public Dictionary<string, (HttpStatusCode Status, string Body)> Apis { get; } = [];
    public List<string> Asked { get; } = [];

    protected override Task<HttpResponseMessage> SendAsync(HttpRequestMessage request, CancellationToken ct)
    {
        Asked.Add(request.RequestUri!.GetLeftPart(UriPartial.Path));
        var table = request.RequestUri.AbsolutePath == "/api" ? Apis : request.RequestUri.AbsolutePath == "/api/about" ? Abouts : null;
        if (table is null || !table.TryGetValue(request.RequestUri.Host, out var a)) return Task.FromResult(new HttpResponseMessage(HttpStatusCode.NotFound));
        return Task.FromResult(new HttpResponseMessage(a.Status) { Content = new StringContent(a.Body, Encoding.UTF8, "application/json") });
    }
}

/// <summary>
/// The new JulOS with the store (docs/ON-BASE.md step 4, S4) on the links' host: the docker app is <see cref="FakeDockerApp"/> behind the store's own HTTP seam, JulOS is connected to it with a key of the scope <c>install</c> (a row of <c>app_connections</c> as the base's connect
/// writes it) and the setting names it. What the owner does is what a browser sends (the pages and their posts, with the press a step asks for).
/// </summary>
internal sealed class StoreHost : IAsyncDisposable
{
    public const string DockerOrigin = "https://docker.example.com";

    public FakeDockerApp Docker { get; } = new();
    public FakeApps Apps { get; } = new();
    public LinksHost Links { get; private set; } = null!;

    /// <param name="withIssuer">False: the centre has no address of its own yet (the guided setup of a fresh install, decision 135).</param>
    /// <param name="more">More registrations of a test (the stand-in of Caddy's setup door).</param>
    public static async Task<StoreHost> StartAsync(bool connected = true, bool withIssuer = true, Action<IServiceCollection>? more = null)
    {
        var host = new StoreHost();
        host.Links = await LinksHost.StartAsync(withIssuer, more: s => { more?.Invoke(s); s.AddSingleton(new StoreHttp { Create = _ => new HttpClient(host.Docker) }); s.AddSingleton(new JulOS.Desktop.AboutHttp { Create = _ => new HttpClient(host.Apps) }); });
        if (connected) await host.ConnectDockerAsync();
        return host;
    }

    /// <summary>The setting and the connection as the owner makes them: the setting of the store, and the key the base's connect keeps sealed (scope install).</summary>
    public async Task ConnectDockerAsync(string[]? scopes = null)
    {
        var data = Links.Centre.Data;
        await data.ExecAsync("insert into instance_settings (key, value) values ('store.dockerapp_origin', to_jsonb($1::text)) on conflict (key) do update set value = excluded.value", CancellationToken.None, DockerOrigin);
        var store = Links.Centre.Kit.App.Services.GetRequiredService<AppConnectionStore>();
        await using var tx = await SqlTx.BeginAsync(data, CancellationToken.None);
        await store.SaveAsync(tx, DockerOrigin, ConnectionKind.App, "Docker", DockerOrigin, FakeDockerApp.Key, scopes ?? ["install"], "docker", null, null, null, null, null, OldInstall.OwnerId, CancellationToken.None);
        await tx.CommitAsync(CancellationToken.None);
    }

    public string Owner => Links.Owner;
    public string Member => Links.Member;

    /// <summary>A GET as a browser makes it: the old progress page leads on to the app's page (decision 150) and is followed.</summary>
    public async Task<LinksHost.R> GetAsync(string path, string? session = null)
    {
        var answer = await Links.GetAsync(path, session ?? Owner);
        return answer.Status == HttpStatusCode.SeeOther && path.StartsWith("/store/installs/", StringComparison.Ordinal) ? await Links.GetAsync(answer.Location!, session ?? Owner) : answer;
    }

    /// <summary>The owner's post of a page's form, with the press of "Really?" when the step asks it (decision 762).</summary>
    public Task<LinksHost.R> PostAsync(string path, params (string, string)[] fields) => Links.PostAsync(path, Owner, OldInstall.OwnerId, fields);

    /// <summary>
    /// A press of the button as the browser sends it (decision 465, AUTH-15): the page is read, its form carries the form token and the purpose
    /// (<c>_confirms</c>), and exactly those fields are posted back with the person's own, without the header of a script. The purpose the page carries is given back for the test to check.
    /// </summary>
    public async Task<(LinksHost.R Answer, string? Purpose)> PressAsync(string path, params (string, string)[] fields)
    {
        var page = await GetAsync(path);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        string? Hidden(string name) => System.Text.RegularExpressions.Regex.Match(page.Html, "<input[^>]*name=\"" + name + "\"[^>]*value=\"([^\"]*)\"") is { Success: true } m ? Decode(m.Groups[1].Value) : null;
        var token = Hidden("_token");
        var purpose = Hidden("_confirms");
        Assert.NotNull(token);
        var body = fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2)).Append(new("_token", token!));
        if (purpose is not null) body = body.Append(new("_confirms", purpose));
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(body) };
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: false) + "=" + Owner);
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Accept-Language", "en");
        using var response = await Links.Centre.Client.SendAsync(request);
        return (new(response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.Location?.OriginalString), purpose);
    }

    /// <summary>
    /// A tap on a tile of the store (decision 118): the small form of the tile is posted as the browser sends it, from a session that confirmed itself long ago and with exactly the fields the tile carries (the token, nothing else): no proof, no <c>_confirms</c>, no address.
    /// The page of the form is given back with the form of that very address (the test reads it from the page <c>/store</c>, or from <paramref name="from"/>).
    /// </summary>
    public async Task<(LinksHost.R Answer, string Page)> TapAsync(string path, string from = "/store")
    {
        await Links.Centre.Data.ExecAsync("update sessions set confirmed_at = $2 where user_id = $1", CancellationToken.None, OldInstall.OwnerId, Links.Centre.Clock.GetUtcNow() - TimeSpan.FromMinutes(10));
        var page = await GetAsync(from);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        var form = System.Text.RegularExpressions.Regex.Match(page.Html, "<form[^>]*action=\"" + System.Text.RegularExpressions.Regex.Escape(path) + "\"[^>]*>(.*?)</form>", System.Text.RegularExpressions.RegexOptions.Singleline);
        Assert.True(form.Success, "the tile has no form for " + path);
        var fields = System.Text.RegularExpressions.Regex.Matches(form.Groups[1].Value, "<input[^>]*name=\"([^\"]*)\"[^>]*value=\"([^\"]*)\"[^>]*>").Select(m => new KeyValuePair<string, string>(m.Groups[1].Value, Decode(m.Groups[2].Value))).ToList();
        Assert.DoesNotContain(fields, f => f.Key is "_confirms" or "host" or "reach");
        Assert.Contains(fields, f => f.Key == "_token");
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields) };
        request.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: false) + "=" + Owner);
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Accept-Language", "en");
        using var response = await Links.Centre.Client.SendAsync(request);
        return (new(response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.Location?.OriginalString), page.Html);
    }

    private static string Decode(string s) => WebUtility.HtmlDecode(s);

    public static Guid JobIdOf(LinksHost.R r)
    {
        Assert.Equal(HttpStatusCode.SeeOther, r.Status);
        return Guid.Parse(r.Location!["/store/installs/".Length..]);
    }

    /// <summary>The code JulOS sent the docker app in the link to the hub (the only place that holds it).</summary>
    public string SentCode() =>
        Docker.Requests.Last(r => r.Method == HttpMethod.Post && r.Path.EndsWith("/installs", StringComparison.Ordinal) && r.Body.TryGetProperty("hubLink", out _)).Body.GetProperty("hubLink").GetProperty("code").GetString()!;

    /// <summary>One round of the worker of the store, by hand (what it does every 3 seconds).</summary>
    public async Task<int> PollAsync()
    {
        var s = Links.Centre.Kit.App.Services;
        return await InstallPoll.RunOnceAsync(s.GetRequiredService<NpgsqlDataSource>(), s.GetRequiredService<DockerAppClient>(), s.GetRequiredService<Base.Accounts.ConnectStore>(), s.GetRequiredService<StoreSettings>(), s.GetRequiredService<TimeProvider>(), CancellationToken.None, memory: s.GetRequiredService<StoreMemory>(), audit: s.GetRequiredService<Base.Accounts.AuditStore>());
    }

    /// <summary>The origins a window of the desktop may frame (<see cref="JulOS.Links.AppOrigins"/>, the list step 5 gives the desktop).</summary>
    public async Task<IReadOnlyList<string>> OriginsAsync() =>
        await JulOS.Links.AppOrigins.ReadAsync(Links.Centre.Kit.App.Services.GetRequiredService<NpgsqlDataSource>(), CancellationToken.None);

    public async ValueTask DisposeAsync() => await Links.DisposeAsync();

}
