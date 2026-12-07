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
/// one registered app (<see cref="OldInstall.AppId"/>, where the member has the role editor) is made reachable with its address and its own id. The calls are real requests to the door with the key and the headers of a client; the clock is steered.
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

    public static async Task<ToolsHost> StartAsync(bool connectAi = true)
    {
        var host = new ToolsHost { Centre = await IssuerHost.StartAsync() };
        host.Key = ConnectRules.NewKey();
        if (connectAi)
        {
            await host.Data.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, $2, 'The AI app', $3, $4, $5, now(), 'ai', $6)",
                Guid.NewGuid(), AiOrigin, AiOrigin + "/connect/back", new[] { "tools" }, ConnectRules.Hash(host.Key), OldInstall.IssuerAddress);
            await host.Data.ExecAsync("insert into instance_settings (key, value) values ('tools.ai_origin', to_jsonb($1::text))", AiOrigin);
        }
        await host.Data.ExecAsync("insert into tool_apps (app_id, origin, tool_app) values ($1, $2, $3)", OldInstall.AppId, AppOrigin, ToolApp);
        return host;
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

    public static string Fingerprint(string json) => ToolArguments.Fingerprint(json);

    /// <summary>One statement call: the person is the member of the made-up install; <paramref name="arguments"/> is JSON text.</summary>
    public Task<Answer> StatementAsync(string tool = "save_item", string arguments = "{\"title\":\"x\"}", string? chat = null, Guid? proposal = null, string kind = "agent", bool outside = true, Guid? sub = null, string app = AppOrigin, string? client = ClientA) =>
        SendAsync(HttpMethod.Post, ToolPaths.Statement, Compose(sub ?? OldInstall.MemberSub, app, kind, tool, arguments, outside, chat, proposal, null, null, null), client);

    public Task<Answer> ProposeAsync(string tool = "save_item", string arguments = "{\"title\":\"x\"}", string danger = "routine", string? chat = null, string kind = "agent", Guid? sub = null, string? client = ClientA) =>
        SendAsync(HttpMethod.Post, ToolPaths.Proposals, Compose(sub ?? OldInstall.MemberSub, AppOrigin, kind, tool, arguments, null, chat, null, danger, "Add an entry", "Adds the entry x"), client);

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
        if (level != "none") await Data.ExecAsync("insert into tool_client_apps (client_id, app_id, level) values ($1, $2, $3)", id, OldInstall.AppId, level);
    }

    /// <summary>Makes the client of the AI app's client by a first call (level none) and gives it the level.</summary>
    public async Task<Guid> ClientAsync(string level = "propose", string via = ClientA)
    {
        if (await Data.ScalarAsync<long>("select count(*) from tool_clients where via_client = $1", via) == 0) await StatementAsync(client: via);
        await SetLevelAsync(level, via);
        return await Data.ScalarAsync<Guid>("select id from tool_clients where via_client = $1", via);
    }

    public async ValueTask DisposeAsync() => await Centre.DisposeAsync();
}
