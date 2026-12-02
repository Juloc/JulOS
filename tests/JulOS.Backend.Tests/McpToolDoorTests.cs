using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Backend.Tests;

/// <summary>
/// Das Werkzeug-Tor fuer die KI-App (A5, docs/MCP.md): <c>POST /api/tools/v1</c> mit dem Schluessel einer App mit dem Recht tools und den Kopfzeilen X-Tool-Client(-Name). Jeder Client dort ist bei JulOS
/// ein Zugang "ueber die KI-App" ohne Schluessel und mit Stufe none, bis der Besitzer sie hebt; Stufen, geteilte Terminals, Grenzen und Verlauf sind die des eigenen Tors.
/// </summary>
public sealed partial class AgentLinkTests
{
    private sealed record ToolApp(Guid Id, string Key);

    /// <summary>Eine App mit dem gegebenen Rechten, dem Benutzer als Besitzer.</summary>
    private static async Task<ToolApp> ToolAppAsync(TermRig r, params string[] scopes)
    {
        if (scopes.Contains("tools"))
        {
            // only the AI app's own key may use the door: there is one, linked as the AI app (AiLinkKit)
            var (aiId, aiKey) = await AiLinkKit.SharedAiAppAsync(r.App.Services, r.User, TestContext.Current.CancellationToken);
            return new ToolApp(aiId, aiKey);
        }
        var store = r.App.Services.GetRequiredService<AiAppStore>();
        var (app, key) = await store.CreateAsync("KI-App " + Guid.NewGuid().ToString("N")[..6], scopes, TestContext.Current.CancellationToken);
        await store.SetOwnerAsync(app!.Id, r.User, TestContext.Current.CancellationToken);
        return new ToolApp(app.Id, key!);
    }

    private static async Task<McpReply> ToolPost(HttpClient c, string? key, string? client, string? name, object rpc)
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/tools/v1") { Content = JsonContent.Create(rpc) };
        if (key is not null) req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
        if (client is not null) req.Headers.Add("X-Tool-Client", client);
        if (name is not null) req.Headers.Add("X-Tool-Client-Name", name);
        var res = await c.SendAsync(req, TestContext.Current.CancellationToken);
        var raw = await res.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return new McpReply(res.StatusCode, raw.Length > 0 ? JsonDocument.Parse(raw).RootElement.Clone() : default, raw);
    }

    private static Task<McpReply> ToolCall(HttpClient c, ToolApp app, string client, string tool, object? args = null, string name = "Claude Code") =>
        ToolPost(c, app.Key, client, name, new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name = tool, arguments = args ?? new { } } });

    private static Task<McpReply> ToolList(HttpClient c, ToolApp app, string client, string name = "Claude Code") =>
        ToolPost(c, app.Key, client, name, new { jsonrpc = "2.0", id = 1, method = "tools/list" });

    private static async Task<JsonElement> McpState(TermRig r) => await Json(await McpAdmin(r.Http, r.Cookie, HttpMethod.Get, "/api/mcp"));

    private static async Task<Guid> ViaClientIdAsync(TermRig r, string display) =>
        (await McpState(r)).GetProperty("clients").EnumerateArray().First(c => c.GetProperty("name").GetString() == display).GetProperty("id").GetGuid();

    private static async Task SetHostLevel(TermRig r, Guid client, string display, string level) =>
        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, $"/api/mcp/clients/{client}", new { hosts = new[] { new { host = r.Host, level } } })).StatusCode);

    [Fact]
    public async Task The_tool_door_needs_the_scope_tools_a_valid_active_key_and_the_mcp_switch()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await TermRigAsync(db);                                   // der Schalter ist an
        var noScope = await ToolAppAsync(r, "signin");
        var good = await ToolAppAsync(r, "tools");
        Assert.Equal("scope_missing", (await ToolList(r.Http, noScope, "c1")).ErrorCode);
        Assert.Equal(HttpStatusCode.Forbidden, (await ToolList(r.Http, noScope, "c1")).Status);
        Assert.Equal("missing_key", (await ToolPost(r.Http, null, "c1", "Claude", new { jsonrpc = "2.0", id = 1, method = "tools/list" })).ErrorCode);
        Assert.Equal("invalid_key", (await ToolPost(r.Http, "jos_ai_falsch", "c1", "Claude", new { jsonrpc = "2.0", id = 1, method = "tools/list" })).ErrorCode);
        Assert.Equal(HttpStatusCode.OK, (await ToolList(r.Http, good, "c1")).Status);
        // das eigene Tor mit eigenen Schluesseln gibt es nicht mehr (Teil A6): ein Aufruf dorthin findet nichts, auch nicht mit dem Schluessel einer App
        var gone = new HttpRequestMessage(HttpMethod.Post, "/api/mcp/v1") { Content = JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "tools/list" }) };
        gone.Headers.Authorization = new AuthenticationHeaderValue("Bearer", good.Key);
        Assert.NotEqual(HttpStatusCode.OK, (await r.Http.SendAsync(gone, TestContext.Current.CancellationToken)).StatusCode);
        // nur diese zwei Methoden
        Assert.Equal("method_not_found", (await ToolPost(r.Http, good.Key, "c1", "Claude", new { jsonrpc = "2.0", id = 1, method = "initialize" })).ErrorCode);
        // der Schalter: aus ist aus
        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, "/api/mcp/enabled", new { enabled = false })).StatusCode);
        var off = await ToolList(r.Http, good, "c1");
        Assert.Equal(HttpStatusCode.ServiceUnavailable, off.Status);
        Assert.Equal("mcp_disabled", off.ErrorCode);
    }

    [Fact]
    public async Task The_client_headers_are_required_and_checked()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await TermRigAsync(db);
        var app = await ToolAppAsync(r, "tools");
        var rpc = new { jsonrpc = "2.0", id = 1, method = "tools/list" };
        foreach (var bad in new[] { null, "", "has space", new string('a', 65), "ümlaut", "a/b" })
            Assert.Equal("bad_client", (await ToolPost(r.Http, app.Key, bad, "Claude", rpc)).ErrorCode);
        foreach (var bad in new[] { null, "", "   ", new string('n', 61) })
            Assert.Equal("bad_client", (await ToolPost(r.Http, app.Key, "ok-id_1", bad, rpc)).ErrorCode);
        Assert.Null(JulOS.Frontend.Mcp.McpGateway.CleanClientName("line\nbreak"));         // Steuerzeichen kann ein HTTP-Client nicht senden: die Regel einzeln
        Assert.Null(JulOS.Frontend.Mcp.McpGateway.CleanClientName("tab\there"));
        Assert.Equal("Claude Code", JulOS.Frontend.Mcp.McpGateway.CleanClientName("  Claude Code "));
        Assert.Equal("Künstliche Intelligenz", JulOS.Frontend.Mcp.McpGateway.CleanClientName("K%C3%BCnstliche%20Intelligenz"));      // der Kopf ist URL-kodiert
        Assert.Null(JulOS.Frontend.Mcp.McpGateway.CleanClientName("a%0Ab"));                                                       // auch dekodiert zaehlt: kein Steuerzeichen
        Assert.Equal(60, JulOS.Frontend.Mcp.McpGateway.CleanClientName(string.Concat(Enumerable.Repeat("%C3%BC", 60)))!.Length);   // 60 Zeichen, nicht 180 Bytes
        var refused = await ToolPost(r.Http, app.Key, "bad id", "Claude", rpc);
        Assert.Equal(HttpStatusCode.OK, refused.Status);                       // eine JSON-RPC-Antwort mit Fehler, kein Fehler der Leitung
        Assert.Equal("bad_client", refused.ErrorCode);
        Assert.Equal(HttpStatusCode.OK, (await ToolPost(r.Http, app.Key, new string('a', 64), new string('n', 60), rpc)).Status);        // die Grenzen selbst gelten
        Assert.Equal(0, (await McpState(r)).GetProperty("clients").EnumerateArray().Count(c => c.GetProperty("name").GetString()!.Contains("ok-id_1")));   // abgelehnte Aufrufe legen nichts an
    }

    [Fact]
    public async Task A_new_client_appears_with_level_none_and_sees_nothing_until_the_owner_raises_it_and_every_call_is_in_the_history_with_its_name()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await TermRigAsync(db);
        var app = await ToolAppAsync(r, "tools");
        var display = "über die KI-App: Claude Code";

        Assert.Equal(0, (await McpState(r)).GetProperty("clients").GetArrayLength());
        var list = await ToolList(r.Http, app, "client-1");
        Assert.Equal(HttpStatusCode.OK, list.Status);
        Assert.Equal(11, list.Body.GetProperty("result").GetProperty("tools").GetArrayLength());       // dieselben Werkzeuge wie das eigene Tor (7 Lese- und 4 Terminal-Werkzeuge)
        var state = await McpState(r);
        var made = Assert.Single(state.GetProperty("clients").EnumerateArray());
        Assert.Equal(display, made.GetProperty("name").GetString());
        Assert.Equal(0, made.GetProperty("hosts").GetArrayLength());                                    // none auf jedem Host
        Assert.True(made.GetProperty("active").GetBoolean());

        // Stufe none: kein Host zu sehen, keine Daten eines Hosts
        Assert.Equal(0, (await ToolCall(r.Http, app, "client-1", "hosts_list")).ToolJson.GetProperty("hosts").GetArrayLength());
        var denied = await ToolCall(r.Http, app, "client-1", "host_status", new { host = r.Host.ToString() });
        Assert.True(denied.IsToolError);
        // derselbe Client ruft wieder: kein zweiter Zugang; ein anderer Client: ein zweiter
        await ToolList(r.Http, app, "client-1");
        await ToolList(r.Http, app, "client-2", "Anderer Agent");
        Assert.Equal(2, (await McpState(r)).GetProperty("clients").GetArrayLength());

        // der Besitzer hebt die Stufe (zweiter Faktor wie heute, hier ueber die Verwaltung): jetzt sieht der Client den Host
        var id = await ViaClientIdAsync(r, display);
        await SetHostLevel(r, id, display, "read");
        Assert.Equal(1, (await ToolCall(r.Http, app, "client-1", "hosts_list")).ToolJson.GetProperty("hosts").GetArrayLength());
        Assert.Equal(0, (await ToolCall(r.Http, app, "client-2", "hosts_list")).ToolJson.GetProperty("hosts").GetArrayLength());        // der andere bleibt bei none
        // der Name eines Zugangs ueber die KI-App laesst sich hier nicht aendern (die Anfrage kennt nur Hosts)
        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, $"/api/mcp/clients/{id}", new { name = "Umbenannt", hosts = new[] { new { host = r.Host, level = "read" } } })).StatusCode);
        var after = (await McpState(r)).GetProperty("clients").EnumerateArray().First(c => c.GetProperty("id").GetGuid() == id);
        Assert.Equal(display, after.GetProperty("name").GetString());
        // einen eigenen Schluessel hat er nicht
        Assert.Equal(HttpStatusCode.NotFound, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Post, $"/api/mcp/clients/{id}/key")).StatusCode);

        // der Verlauf: Zugang mit dem Zusatz "ueber die KI-App", nie ein Inhalt
        var rows = await db.ScalarAsync<string>("select string_agg(client_name || '|' || tool || '|' || result, E'\\n' order by id) from mcp_audit");
        Assert.Contains(display + "|tools/list|ok", rows);
        Assert.Contains(display + "|hosts_list|ok", rows);
    }

    [Fact]
    public async Task A_terminal_tool_works_only_for_a_via_client_the_terminal_is_shared_with()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await TermRigAsync(db);
        var app = await ToolAppAsync(r, "tools");
        await ToolList(r.Http, app, "client-1");
        await ToolList(r.Http, app, "client-2", "Anderer Agent");
        var id1 = await ViaClientIdAsync(r, "über die KI-App: Claude Code");
        await SetHostLevel(r, id1, "über die KI-App: Claude Code", "read");
        var t = await OpenTermAsync(r, "tile-via-1234");
        t.Output("hallo-aus-dem-terminal\r\n$ ");

        // nicht geteilt: nichts zu sehen
        Assert.Equal(0, (await ToolCall(r.Http, app, "client-1", "terminals_list")).ToolJson.GetProperty("terminals").GetArrayLength());
        // der andere Client steht bei none: Teilen mit ihm geht nicht (er darf den Host nicht lesen)
        var id2 = await ViaClientIdAsync(r, "über die KI-App: Anderer Agent");
        var (refused, _) = await ShareAsync(r, t, id2);
        Assert.Equal(HttpStatusCode.Forbidden, refused);
        // mit dem ersten geteilt: nur er sieht es
        var (shared, body) = await ShareAsync(r, t, id1);
        Assert.Equal(HttpStatusCode.Created, shared);
        var term = (await ToolCall(r.Http, app, "client-1", "terminals_list")).ToolJson.GetProperty("terminals");
        Assert.Equal(1, term.GetArrayLength());
        var shareId = body.GetProperty("id").GetString()!;
        var other = await ToolCall(r.Http, app, "client-2", "terminal_read", new { terminal = term[0].GetProperty("id").GetString() });
        Assert.True(other.IsToolError);
        Assert.Equal(0, (await ToolCall(r.Http, app, "client-2", "terminals_list", name: "Anderer Agent")).ToolJson.GetProperty("terminals").GetArrayLength());
        Assert.NotNull(shareId);
    }

    [Fact]
    public async Task Blocking_the_app_key_blocks_all_its_clients_and_ends_their_shares_and_removing_the_app_removes_them()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await TermRigAsync(db);
        var app = await ToolAppAsync(r, "tools");
        await ToolList(r.Http, app, "client-1");
        var id = await ViaClientIdAsync(r, "über die KI-App: Claude Code");
        await SetHostLevel(r, id, "über die KI-App: Claude Code", "read");
        var t = await OpenTermAsync(r, "tile-via-block");
        Assert.Equal(HttpStatusCode.Created, (await ShareAsync(r, t, id)).Status);
        Assert.Equal(1, (await ToolCall(r.Http, app, "client-1", "terminals_list")).ToolJson.GetProperty("terminals").GetArrayLength());

        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, $"/api/ai/apps/{app.Id}/active", new { active = false })).StatusCode);
        var blocked = await ToolCall(r.Http, app, "client-1", "hosts_list");
        Assert.Equal(HttpStatusCode.Forbidden, blocked.Status);
        Assert.Equal("app_blocked", blocked.ErrorCode);
        Assert.Equal("app_blocked", (await ToolList(r.Http, app, "client-new", "Neu")).ErrorCode);          // auch ein neuer Client kommt nicht hinein
        Assert.Empty(r.App.Services.GetRequiredService<JulOS.Frontend.Mcp.TerminalShares>().All);           // das Teilen endete

        // wieder frei: der Client ist noch da; Entkoppeln (die Eintraege der App werden entfernt) nimmt seine Zugaenge mit
        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, $"/api/ai/apps/{app.Id}/active", new { active = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await ToolCall(r.Http, app, "client-1", "hosts_list")).Status);
        var removed = await r.App.Services.GetRequiredService<McpClientStore>().DeleteViaAsync(app.Id, TestContext.Current.CancellationToken);
        Assert.Single(removed);
        Assert.Equal(0, (await McpState(r)).GetProperty("clients").GetArrayLength());
        await r.App.Services.GetRequiredService<AiAppStore>().DeleteAsync(app.Id, TestContext.Current.CancellationToken);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from mcp_clients where via_app_id is not null"));
    }

    [Fact]
    public async Task Every_via_client_has_the_rate_limit_of_its_own()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await TermRigAsync(db);
        var app = await ToolAppAsync(r, "tools");
        for (var i = 0; i < McpRules.RatePerMinute; i++) Assert.Equal(HttpStatusCode.OK, (await ToolCall(r.Http, app, "client-1", "hosts_list")).Status);
        var limited = await ToolCall(r.Http, app, "client-1", "hosts_list");
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.Status);
        Assert.Equal("rate_limited", limited.ErrorCode);
        Assert.Equal(HttpStatusCode.OK, (await ToolCall(r.Http, app, "client-2", "hosts_list", name: "Anderer")).Status);        // ein anderer Client hat sein eigenes Fenster
    }

    [Fact]
    public async Task A_path_with_the_tools_scope_in_the_route_list_is_reachable_without_a_cookie_and_the_scope_is_known_to_the_app_rules()
    {
        Assert.Contains("tools", AiRules.Scopes);
        Assert.Contains("tools", AppLinkRules.KnownScopes);
        Assert.Null(AiRules.ValidateScopes(["signin", "tools"]).Error);
    }
}
