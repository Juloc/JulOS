using System.Net;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using JulOS.Tests.Hub;
using JulOS.Tests.Import;
using JulOS.Tools;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Tools;

/// <summary>
/// The new JulOS as the door of the AI app's tool calls, in memory, on the made-up imported old install (<see cref="IssuerHost"/>): the AI app is connected with the scope tools (the base's connect: a row of <c>connected_apps</c> with a key), the setting says which app it is, and
/// one registered app (<see cref="OldInstall.AppId"/>, where the member has the role editor) is made reachable by a live link with the right tools that says its address and its own id. The calls are real requests to the door with the key and the headers of a client; the clock is steered.
/// </summary>
internal sealed class ToolsHost : IAsyncDisposable
{
    public const string AiOrigin = "https://ai.example.com", AppOrigin = "https://app.example.com", ToolApp = "todo";
    public const string ClientA = "client-a-0001", ClientB = "client-b-0002";

    public IssuerHost Centre { get; private set; } = null!;
    public string Key { get; private set; } = "";
    public HttpClient Client => Centre.Client;
    public NpgsqlData Data => new(Centre.Data);
    public ManualTime Clock => Centre.Clock;

    /// <summary>The data source as the tests use it (a thin view so a test says <c>Data.ExecAsync(...)</c>).</summary>
    public readonly struct NpgsqlData(Npgsql.NpgsqlDataSource source)
    {
        public Task<int> ExecAsync(string sql, params object?[] args) => source.ExecAsync(sql, CancellationToken.None, args);
        public async Task<T> ScalarAsync<T>(string sql, params object?[] args) => (await source.ScalarAsync<T>(sql, CancellationToken.None, args))!;
    }

    /// <summary>The registered app the tools are for (the made-up old install's app unless the host was made over another centre).</summary>
    public Guid AppId { get; private set; } = OldInstall.AppId;

    /// <summary>The address statements are for (the <c>app</c> of a call).</summary>
    public string AppAddress { get; private set; } = AppOrigin;

    public static async Task<ToolsHost> StartAsync(bool connectAi = true, bool link = true) => await OverAsync(await IssuerHost.StartAsync(), OldInstall.AppId, AppOrigin, ToolApp, connectAi, link);

    /// <summary>The door over a centre that already exists (a world with a second host that is the app): the app's address is where statements are for, <paramref name="toolApp"/> its own id.</summary>
    public static async Task<ToolsHost> OverAsync(IssuerHost centre, Guid appId, string appOrigin, string toolApp, bool connectAi = true, bool link = true)
    {
        var host = new ToolsHost { Centre = centre, AppId = appId, AppAddress = appOrigin };
        host.Key = ConnectRules.NewKey();
        if (connectAi)
        {
            await host.Data.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, $2, 'The AI app', $3, $4, $5, now(), 'ai', $6)",
                Guid.NewGuid(), AiOrigin, AiOrigin + "/connect/back", new[] { "tools" }, ConnectRules.Hash(host.Key), OldInstall.IssuerAddress);
            await host.Data.ExecAsync("insert into instance_settings (key, value) values ('tools.ai_origin', to_jsonb($1::text))", AiOrigin);
        }
        // the app's link says its address and its id (decision 32); link false is for a world where the app is linked for real (LinkedToolsTests)
        if (link) await host.LinkAsync(appId, appOrigin, toolApp);
        return host;
    }

    /// <summary>Links the app the way a connect does: a row of the base with a live key and the right <c>tools</c> (an origin that is connected already is taken over, as the base's connect replaces the key), and the row of JulOS beside it that says which app of the centre it is. Returns the id of the connected app.</summary>
    public async Task<Guid> LinkAsync(Guid appId, string origin, string toolApp, string scopes = "tools")
    {
        var linked = await Data.ScalarAsync<Guid>("""
            insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, revoked_at, client_id, base_url)
            values ($1, $2, 'The app', $3, $4, $5, now(), null, $6, $7)
            on conflict (lower(origin)) do update set scopes = excluded.scopes, key_hash = excluded.key_hash, linked_at = excluded.linked_at, revoked_at = null, client_id = excluded.client_id
            returning id
            """, Guid.NewGuid(), origin, origin + "/connect/back", scopes.Split(','), ConnectRules.Hash(ConnectRules.NewKey()), toolApp, OldInstall.IssuerAddress);
        await Data.ExecAsync("insert into app_links (connected_app_id, oidc_app_id, app_id, origin) values ($1, $2, $3, $4) on conflict (connected_app_id) do update set oidc_app_id = excluded.oidc_app_id, app_id = excluded.app_id", linked, appId, toolApp, origin);
        return linked;
    }

    // ---- the door ----

    public sealed record Answer(HttpStatusCode Status, JsonElement Body, string Raw, string? RetryAfter)
    {
        public string? Code => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty("error", out var e) && e.TryGetProperty("code", out var c) ? c.GetString() : null;
        public string? Text(string name) => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    }

    public async Task<Answer> SendAsync(HttpMethod method, string path, object? body = null, string? client = ClientA, string name = "Claude Code", string? key = null)
    {
        using var request = new HttpRequestMessage(method, path);
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + (key ?? Key));
        if (client is not null) { request.Headers.TryAddWithoutValidation("X-Tool-Client", client); request.Headers.TryAddWithoutValidation("X-Tool-Client-Name", Uri.EscapeDataString(name)); }
        if (body is not null) request.Content = new StringContent(body is string s ? s : JsonSerializer.Serialize(body), Encoding.UTF8, "application/json");
        using var response = await Client.SendAsync(request);
        var raw = await response.Content.ReadAsStringAsync();
        JsonElement json = default;
        if (raw.Length > 0) { try { json = JsonDocument.Parse(raw).RootElement.Clone(); } catch (JsonException) { } }
        return new Answer(response.StatusCode, json, raw, response.Headers.TryGetValues("Retry-After", out var ra) ? ra.First() : null);
    }

    public static string Fingerprint(string json) { using var d = JsonDocument.Parse(json); return Base.Web.ToolArgs.Fingerprint(d.RootElement); }

    /// <summary>One statement call: the person is the member of the made-up install; <paramref name="arguments"/> is JSON text.</summary>
    public Task<Answer> StatementAsync(string tool = "save_item", string arguments = "{\"title\":\"x\"}", string? chat = null, Guid? proposal = null, string kind = "agent", bool outside = true, Guid? sub = null, string? app = null, string? client = ClientA) =>
        SendAsync(HttpMethod.Post, ToolPaths.Statement, Compose(sub ?? OldInstall.MemberSub, app ?? AppAddress, kind, tool, arguments, outside, chat, proposal, null, null, null), client);

    public Task<Answer> ProposeAsync(string tool = "save_item", string arguments = "{\"title\":\"x\"}", string danger = "routine", string? chat = null, string kind = "agent", Guid? sub = null, string? client = ClientA) =>
        SendAsync(HttpMethod.Post, ToolPaths.Proposals, Compose(sub ?? OldInstall.MemberSub, AppAddress, kind, tool, arguments, null, chat, null, danger, "Add an entry", "Adds the entry x"), client);

    private static string Compose(Guid sub, string app, string kind, string tool, string arguments, bool? outside, string? chat, Guid? proposal, string? danger, string? title, string? preview)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("sub", sub.ToString()); w.WriteString("app", app); w.WriteString("kind", kind); w.WriteString("tool", tool);
            w.WritePropertyName("arguments"); using (var doc = JsonDocument.Parse(arguments)) doc.RootElement.WriteTo(w);
            if (outside is { } o) w.WriteBoolean("outside", o);
            if (chat is not null) w.WriteString("chat", chat);
            if (proposal is { } p) w.WriteString("proposal", p.ToString());
            if (danger is not null) w.WriteString("danger", danger);
            if (title is not null) w.WriteString("title", title);
            if (preview is not null) w.WriteString("preview", preview);
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    /// <summary>The claims of a statement the door signed (no signature check here: the signing is the centre's and has its own tests).</summary>
    public static JsonElement Claims(string jwt) => JsonDocument.Parse(Convert.FromBase64String(jwt.Split('.')[1].Replace('-', '+').Replace('_', '/').PadRight((jwt.Split('.')[1].Length + 3) / 4 * 4, '='))).RootElement.Clone();

    // ---- what the person set ----

    /// <summary>The level of a client in the app, as the person set it (the page and its services have their own tests).</summary>
    public async Task SetLevelAsync(string level, string via = ClientA)
    {
        var id = await Data.ScalarAsync<Guid>("select id from tool_clients where via_client = $1", via);
        await Data.ExecAsync("delete from tool_client_apps where client_id = $1", id);
        if (level != "none") await Data.ExecAsync("insert into tool_client_apps (client_id, app_id, level) values ($1, $2, $3)", id, AppId, level);
    }

    /// <summary>Makes the client of the AI app's client by a first call (level none) and gives it the level.</summary>
    public async Task<Guid> ClientAsync(string level = "propose", string via = ClientA)
    {
        if (await Data.ScalarAsync<long>("select count(*) from tool_clients where via_client = $1", via) == 0) await StatementAsync(client: via);
        await SetLevelAsync(level, via);
        return await Data.ScalarAsync<Guid>("select id from tool_clients where via_client = $1", via);
    }

    // ---- the person's side: the pages, with a session and, for a dangerous step, the proof of the last minutes as the confirm page writes it ----

    public sealed class Person(ToolsHost host, string session)
    {
        public Task<HttpResponseMessage> GetAsync(string path)
        {
            var request = host.Centre.Kit.Get(path, session);
            request.Headers.Add("Accept-Language", "en");
            return host.Centre.Kit.Client.SendAsync(request);
        }

        public async Task<string> HtmlAsync(string path) { using var r = await GetAsync(path); return await r.Content.ReadAsStringAsync(); }

        /// <summary>A post as the page's form sends it; with <paramref name="confirm"/> the person also presses "Really?" when the step asks it (AUTH-15, decision 762).</summary>
        public async Task<(HttpStatusCode Status, string Html, string? Location)> PostAsync(string path, bool confirm, params (string, string)[] fields)
        {
            var answer = await SendAsync(path, fields);
            if (!confirm || !ReallyKit.IsReally(answer.Status, answer.Html)) return answer;
            var (action, question) = ReallyKit.Question(answer.Html);
            return await SendAsync(action, question);
        }

        private async Task<(HttpStatusCode Status, string Html, string? Location)> SendAsync(string path, (string, string)[] fields)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))) };
            request.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: false) + "=" + session);
            request.Headers.Add("Origin", "http://localhost");
            request.Headers.Add("X-Base", "1");
            request.Headers.Add("Accept-Language", "en");
            using var response = await host.Client.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.Location?.OriginalString);
        }
    }

    public async Task<Person> PersonAsync(Guid userId) => new(this, await Centre.SessionOfAsync(userId));

    /// <summary>The id of the proposal a call made, from the answer of the door.</summary>
    public static Guid ProposalOf(Answer a) => Guid.Parse(a.Text("proposal")!);

    /// <summary>The fingerprint the sheet of a proposal echoes in its buttons (the person's side reads it from the page, as the browser would send it).</summary>
    public Task<string> FingerprintOfAsync(Guid proposal) => Data.ScalarAsync<string>("select fingerprint from tool_proposals where id = $1", proposal);

    public async ValueTask DisposeAsync() => await Centre.DisposeAsync();
}
