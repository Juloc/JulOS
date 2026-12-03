using System.Net;
using System.Net.Http.Headers;
using System.Net.Http.Json;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Frontend.Auth;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Backend.Tests;

/// <summary>
/// Die Werkzeuge fuer KI-Agenten, Stufe 1 (docs/MCP.md), am Werkzeug-Tor /api/tools/v1 (seit Teil A6 der einzige Weg): durch die echte Middleware und die Datenbank, mit einem Fake-Agenten im Speicher. Ein "Zugang"
/// ist ein Client ueber die KI-App; sein "Schluessel" in diesen Tests ist <c>App-Schluessel~Client-Kennung~Name</c> (McpClientFor): McpPost trennt ihn in den Bearer-Schluessel der App und die Kopfzeile X-Tool-Client. Geprueft wird nur, was sicherheitskritisch ist:
/// Schalter aus, kein und falscher Schluessel (mit Sperre je Adresse), gesperrter, abgelaufener, geloeschter Zugang, ein Host ausserhalb der Liste ist "nicht gefunden", kein Werkzeug zum
/// Ausfuehren oder Freigeben, kein gespeichertes Geheimnis in einer Antwort (auch keins, das ein Host in einem Namen mitbringt), der Verlauf ohne Inhalt, Einstellungen nur mit Sitzung und zweitem Faktor.
/// </summary>
public sealed partial class AgentLinkTests
{
    private const string McpSecretKey = "AAECAwQFBgcICQoLDA0ODxAREhMUFRYXGBkaGxwdHh8=";
    private static readonly Dictionary<string, string> McpEnv = new() { ["JULOS_SECRET_KEY"] = McpSecretKey };
    private static readonly string[] McpTools = ["hosts_list", "host_status", "host_updates", "host_services", "host_docker", "host_history", "alerts_recent"];
    private static readonly string[] McpTerminalToolNames = ["terminals_list", "terminal_read", "terminal_send", "terminal_wait"];

    private sealed record McpReply(HttpStatusCode Status, JsonElement Body, string Raw)
    {
        public string? ErrorCode => Body.ValueKind == JsonValueKind.Object && Body.TryGetProperty("error", out var e) && e.TryGetProperty("data", out var d) ? d.GetProperty("code").GetString() : null;
        public bool IsToolError => Body.GetProperty("result").GetProperty("isError").GetBoolean();
        public string ToolText => Body.GetProperty("result").GetProperty("content")[0].GetProperty("text").GetString()!;
        public JsonElement ToolJson => JsonDocument.Parse(ToolText).RootElement.Clone();
    }

    private static async Task<McpReply> McpPost(HttpClient c, string? key, object rpc, string scheme = "Bearer")
    {
        var req = new HttpRequestMessage(HttpMethod.Post, "/api/tools/v1") { Content = JsonContent.Create(rpc) };      // so ruft die KI-App: kein Cookie, keine Sonderkopfzeile, kein Origin
        if (key is not null)
        {
            var parts = key.Split('~', 3);
            req.Headers.Authorization = new AuthenticationHeaderValue(scheme, parts[0]);
            req.Headers.Add("X-Tool-Client", parts.Length > 1 ? parts[1] : "test-client");
            req.Headers.Add("X-Tool-Client-Name", parts.Length > 2 ? parts[2] : "Test");
        }
        var res = await c.SendAsync(req, TestContext.Current.CancellationToken);
        var raw = await res.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return new McpReply(res.StatusCode, raw.Length > 0 ? JsonDocument.Parse(raw).RootElement.Clone() : default, raw);
    }

    private static Task<McpReply> McpTool(HttpClient c, string? key, string name, object? args = null) =>
        McpPost(c, key, new { jsonrpc = "2.0", id = 1, method = "tools/call", @params = new { name, arguments = args ?? new { } } });

    private static async Task<HttpResponseMessage> McpAdmin(HttpClient c, string cookie, HttpMethod method, string url, object? body = null)
    {
        var req = new HttpRequestMessage(method, url);
        if (body is not null) req.Content = JsonContent.Create(body);
        if (method != HttpMethod.Get) { req.Headers.Add("X-JulOS", "1"); req.Headers.Add("Origin", "http://localhost"); }
        req.Headers.Add("Cookie", cookie);
        return await c.SendAsync(req, TestContext.Current.CancellationToken);
    }

    private static async Task McpOn(HttpClient c, string cookie) =>
        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(c, cookie, HttpMethod.Put, "/api/mcp/enabled", new { enabled = true })).StatusCode);

    /// <summary>
    /// Ein Zugang ueber die KI-App: eine App mit dem Recht tools (Besitzer: der Benutzer), ein erster Aufruf des Clients legt den Zugang an, dann kommen die Hosts mit ihrer Stufe. Gibt die Kennung des Zugangs und
    /// den "Schluessel" (<c>App-Schluessel~Client-Kennung~Name</c>) zurueck. Die Kennung des Clients folgt dem Namen, damit derselbe Name denselben Zugang meint.
    /// </summary>
    private static Task<(Guid Id, string Key)> McpClientFor(Server app, HttpClient c, string cookie, string name, params (Guid Host, string Level)[] hosts) => McpClientForUser(null, app, c, cookie, name, hosts);

    private static async Task<(Guid Id, string Key)> McpClientForUser(Guid? owner, Server app, HttpClient c, string cookie, string name, params (Guid Host, string Level)[] hosts)
    {
        Guid firstUser;
        await using (var q = app.Services.GetRequiredService<Npgsql.NpgsqlDataSource>().CreateCommand("select id from users order by created_at limit 1"))
            firstUser = (Guid)(await q.ExecuteScalarAsync(TestContext.Current.CancellationToken))!;
        // there is one AI app (the only key the tool door accepts); a second person's client is one of its clients that belongs to that person
        var (madeId, appKey) = await AiLinkKit.SharedAiAppAsync(app.Services, firstUser, TestContext.Current.CancellationToken);
        var viaId = new string(name.Where(char.IsLetterOrDigit).ToArray());
        if (owner is { } person && person != firstUser)
        {
            viaId += "-second";                                       // the AI app's client ids are unique per key: the second person's client has its own
            await app.Services.GetRequiredService<McpClientStore>().CreateViaAsync(person, madeId, viaId, ViaPrefix + name, TestContext.Current.CancellationToken);
        }
        var key = appKey + "~" + viaId + "~" + Uri.EscapeDataString(name);
        var first = await McpPost(c, key, new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        Assert.Equal(HttpStatusCode.OK, first.Status);
        var state = await Json(await McpAdmin(c, cookie, HttpMethod.Get, "/api/mcp"));
        var id = state.GetProperty("clients").EnumerateArray().First(x => x.GetProperty("name").GetString() == ViaPrefix + name).GetProperty("id").GetGuid();
        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(c, cookie, HttpMethod.Put, $"/api/mcp/clients/{id}", new { hosts = hosts.Select(h => new { host = h.Host, level = h.Level }) })).StatusCode);
        return (id, key);
    }

    private const string ViaPrefix = "über die KI-App: ";

    private static async Task<Guid> SecondHost(HttpClient c, string cookie, string name = "Zweiter")
    {
        var res = await c.SendAsync(Post("/api/hosts", new { name }, cookie), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, res.StatusCode);
        return (await Json(res)).GetProperty("id").GetGuid();
    }

    [Fact]
    public async Task Mcp_is_off_until_it_is_switched_on_and_then_the_path_answers_503_mcp_disabled()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, settings: McpEnv);
        await using var r = await RigAsync(db, app);
        const string key = "jos_mcp_anything";

        var off = await McpPost(r.Http, key, new { jsonrpc = "2.0", id = 1, method = "initialize" });
        Assert.Equal(HttpStatusCode.ServiceUnavailable, off.Status);
        Assert.Equal("mcp_disabled", off.ErrorCode);
        Assert.Equal("mcp_disabled", (await McpPost(r.Http, null, new { jsonrpc = "2.0", id = 1, method = "tools/list" })).ErrorCode);       // auch ohne Schluessel: aus ist aus

        await McpOn(r.Http, r.Cookie);
        Assert.Equal("missing_key", (await McpPost(r.Http, null, new { jsonrpc = "2.0", id = 1, method = "initialize" })).ErrorCode);
        // wieder aus: der Zugang eines Agenten, der schon einen Schluessel hat, endet sofort
        var (_, good) = await McpClientFor(r.App, r.Http, r.Cookie, "Claude Code", (r.Host, "read"));
        Assert.Equal(HttpStatusCode.OK, (await McpTool(r.Http, good, "hosts_list")).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, "/api/mcp/enabled", new { enabled = false })).StatusCode);
        Assert.Equal("mcp_disabled", (await McpTool(r.Http, good, "hosts_list")).ErrorCode);
    }

    [Fact]
    public async Task Access_needs_a_valid_key_and_wrong_keys_are_limited_per_address_before_a_key_is_checked()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, settings: McpEnv);
        await using var r = await RigAsync(db, app);
        await McpOn(r.Http, r.Cookie);
        var (_, key) = await McpClientFor(r.App, r.Http, r.Cookie, "Claude Code", (r.Host, "read"));
        var rpc = new { jsonrpc = "2.0", id = 1, method = "tools/list" };

        Assert.Equal("missing_key", (await McpPost(r.Http, null, rpc)).ErrorCode);
        Assert.Equal("invalid_key", (await McpPost(r.Http, "jos_mcp_falsch", rpc)).ErrorCode);
        Assert.Equal(HttpStatusCode.Unauthorized, (await McpPost(r.Http, key, rpc, scheme: "Basic")).Status);
        // eine Sitzung (Cookie) ist hier kein Zugang, auch nicht mit den Kopfzeilen der Seite
        var cookieOnly = new HttpRequestMessage(HttpMethod.Post, "/api/tools/v1") { Content = JsonContent.Create(rpc) };
        cookieOnly.Headers.Add("Cookie", r.Cookie); cookieOnly.Headers.Add("X-JulOS", "1"); cookieOnly.Headers.Add("Origin", "http://localhost");
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.Http.SendAsync(cookieOnly, TestContext.Current.CancellationToken)).StatusCode);
        // der Schluessel des Zugangs oeffnet nichts anderes in JulOS
        foreach (var url in new[] { "/api/mcp", "/api/hosts", "/api/ai", "/api/connections", "/api/security", "/api/auth/sessions" })
        {
            var req = new HttpRequestMessage(HttpMethod.Get, url); req.Headers.Authorization = new AuthenticationHeaderValue("Bearer", key);
            Assert.Equal(HttpStatusCode.Unauthorized, (await r.Http.SendAsync(req, TestContext.Current.CancellationToken)).StatusCode);
        }
        Assert.Equal(HttpStatusCode.OK, (await McpPost(r.Http, key, rpc)).Status);

        // 20 falsche Schluessel je Minute und Adresse; danach auch der richtige nicht, bis das Fenster um ist
        for (var i = 0; i < 20; i++) await McpPost(r.Http, "jos_mcp_falsch" + i, rpc);
        var blocked = await McpPost(r.Http, key, rpc);
        Assert.Equal(HttpStatusCode.TooManyRequests, blocked.Status);
        Assert.Equal("rate_limited", blocked.ErrorCode);
    }

    [Fact]
    public async Task A_blocked_or_deleted_client_has_no_access_and_each_change_is_in_the_security_history()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, settings: McpEnv);
        await using var r = await RigAsync(db, app);
        await McpOn(r.Http, r.Cookie);
        var (id, key) = await McpClientFor(r.App, r.Http, r.Cookie, "Claude Code", (r.Host, "read"));
        Assert.Equal(HttpStatusCode.OK, (await McpTool(r.Http, key, "hosts_list")).Status);

        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, $"/api/mcp/clients/{id}/active", new { active = false })).StatusCode);
        var blocked = await McpTool(r.Http, key, "hosts_list");
        Assert.Equal(HttpStatusCode.OK, blocked.Status);                           // eine JSON-RPC-Antwort mit Fehler (am Werkzeug-Tor tragen nur Ablehnungen der Leitung einen anderen Status)
        Assert.Equal("client_blocked", blocked.ErrorCode);
        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, $"/api/mcp/clients/{id}/active", new { active = true })).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await McpTool(r.Http, key, "hosts_list")).Status);

        // der Schluessel der App ist der einzige Schluessel: ein Zugang hat keinen eigenen, und es gibt keinen Weg mehr, einen anzulegen oder zu erneuern
        Assert.Contains((await McpAdmin(r.Http, r.Cookie, HttpMethod.Post, "/api/mcp/clients", new { name = "Alt", hosts = Array.Empty<object>() })).StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.Forbidden, HttpStatusCode.MethodNotAllowed });
        Assert.Contains((await McpAdmin(r.Http, r.Cookie, HttpMethod.Post, $"/api/mcp/clients/{id}/key")).StatusCode, new[] { HttpStatusCode.NotFound, HttpStatusCode.Forbidden, HttpStatusCode.MethodNotAllowed });
        Assert.NotEqual(HttpStatusCode.OK, (await r.Http.PostAsync("/api/mcp/v1", JsonContent.Create(new { jsonrpc = "2.0", id = 1, method = "tools/list" }), TestContext.Current.CancellationToken)).StatusCode);       // das eigene Tor gibt es nicht mehr

        // geloescht: der Aufruf legt den Zugang neu an, ohne Host (Stufe none)
        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Delete, $"/api/mcp/clients/{id}")).StatusCode);
        Assert.Equal(0, (await McpTool(r.Http, key, "hosts_list")).ToolJson.GetProperty("hosts").GetArrayLength());

        var history = await db.ScalarAsync<string>("select string_agg(event || ' ' || coalesce(detail, ''), E'\\n' order by id) from security_audit where event like 'mcp.%'");
        foreach (var e in new[] { "mcp.enable", "mcp.client.edit", "mcp.client.block", "mcp.client.unblock", "mcp.client.delete" }) Assert.Contains(e, history);
        Assert.DoesNotContain(key.Split('~')[0], history);       // nie ein Schluessel im Verlauf
    }

    [Fact]
    public async Task A_host_outside_the_clients_list_is_not_found_exactly_like_one_that_does_not_exist()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, settings: McpEnv);
        await using var r = await RigAsync(db, app);
        var other = await SecondHost(r.Http, r.Cookie, "Geheimer Host");
        await McpOn(r.Http, r.Cookie);
        var (_, key) = await McpClientFor(r.App, r.Http, r.Cookie, "Claude Code", (r.Host, "read"), (other, "none"));

        var list = (await McpTool(r.Http, key, "hosts_list")).ToolJson.GetProperty("hosts");
        Assert.Equal(1, list.GetArrayLength());
        Assert.Equal(r.Host, list[0].GetProperty("id").GetGuid());
        Assert.DoesNotContain("Geheimer Host", (await McpTool(r.Http, key, "hosts_list")).Raw);

        foreach (var tool in new[] { "host_status", "host_updates", "host_services", "host_docker", "host_history" })
        {
            var hidden = await McpTool(r.Http, key, tool, new { host = other });
            var byName = await McpTool(r.Http, key, tool, new { host = "Geheimer Host" });
            var missing = await McpTool(r.Http, key, tool, new { host = Guid.NewGuid() });
            Assert.True(hidden.IsToolError, tool);
            Assert.Equal("host_not_found", hidden.ToolJson.GetProperty("error").GetString());
            Assert.Equal(hidden.ToolText, missing.ToolText);          // dieselbe Antwort: nichts verraet, ob es den Host gibt
            Assert.Equal(hidden.ToolText, byName.ToolText);
            Assert.True((await McpTool(r.Http, key, tool, new { host = r.Host })).Status == HttpStatusCode.OK);
        }
        Assert.DoesNotContain(r.Agent.Requests, q => q.Path.Contains(other.ToString()));
        // Stufen, die es noch nicht gibt, sind in Stufe 1 weder waehlbar noch wirksam
        var (idOut, _) = (await McpClientFor(r.App, r.Http, r.Cookie, "Zweiter Agent", (r.Host, "read")));
        var tooMuch = await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, $"/api/mcp/clients/{idOut}", new { hosts = new[] { new { host = r.Host, level = "propose" } } });
        Assert.Equal(HttpStatusCode.BadRequest, tooMuch.StatusCode);
        await db.ExecAsync("insert into mcp_client_hosts (client_id, host_id, level) select id, $1, 'command' from mcp_clients order by created_at limit 1", other);      // gespeichert, aber ohne Wirkung
        Assert.True((await McpTool(r.Http, key, "host_status", new { host = other })).IsToolError);
        // ein Host eines anderen Benutzers oder einer, den es nicht gibt, ist auch beim Anlegen nicht erlaubt
        var unknown = await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, $"/api/mcp/clients/{idOut}", new { hosts = new[] { new { host = Guid.NewGuid(), level = "read" } } });
        Assert.Equal(HttpStatusCode.BadRequest, unknown.StatusCode);
    }

    [Fact]
    public async Task The_tool_list_has_exactly_the_seven_read_tools_and_the_four_terminal_tools_and_nothing_that_runs_approves_or_changes_settings()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, settings: McpEnv);
        await using var r = await RigAsync(db, app);
        await McpOn(r.Http, r.Cookie);
        var (_, key) = await McpClientFor(r.App, r.Http, r.Cookie, "Claude Code", (r.Host, "read"));

        // am Werkzeug-Tor gibt es nur tools/list und tools/call: initialize und ping beantwortet die KI-App selbst
        var init = await McpPost(r.Http, key, new { jsonrpc = "2.0", id = "a", method = "initialize", @params = new { protocolVersion = "2025-06-18" } });
        Assert.Equal("method_not_found", init.ErrorCode);
        Assert.Equal("a", init.Body.GetProperty("id").GetString());
        var tools = (await McpPost(r.Http, key, new { jsonrpc = "2.0", id = 2, method = "tools/list" })).Body.GetProperty("result").GetProperty("tools");
        Assert.Equal(McpTools.Concat(McpTerminalToolNames).Order(), tools.EnumerateArray().Select(t => t.GetProperty("name").GetString()!).Order());
        foreach (var t in tools.EnumerateArray())
        {
            // die Lese-Werkzeuge lesen nur; terminal_send tippt, aber nur in einem Terminal, das der Besitzer geteilt hat (McpTerminalTests)
            Assert.Equal(t.GetProperty("name").GetString() != "terminal_send", t.GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
            Assert.DoesNotMatch("(?i)run|exec|command|shell|approve|allow|confirm|prepare|propose|restart|reboot|update_|set_|settings|level|key|login|password", t.GetProperty("name").GetString()!);
        }
        // und wer eins aufruft, das es nicht gibt, bekommt einen Fehler, keinen Weg dorthin
        foreach (var name in new[] { "action_propose", "action_run", "approve", "shell", "exec", "settings_set", "client_level_set", "logs_read", "run_command", "TOOLS_LIST" })
            Assert.Equal("unknown_tool", (await McpTool(r.Http, key, name, new { host = r.Host })).ErrorCode);
        Assert.Equal("method_not_found", (await McpPost(r.Http, key, new { jsonrpc = "2.0", id = 3, method = "resources/list" })).ErrorCode);
        // Meldungen ohne id (notifications/initialized) werden nur angenommen
        Assert.Equal(HttpStatusCode.Accepted, (await McpPost(r.Http, key, new { jsonrpc = "2.0", method = "notifications/initialized" })).Status);
        // nichts, was einen Host veraendern koennte, wurde je an den Agenten geschickt
        Assert.DoesNotContain(r.Agent.Requests, q => q.Method != "GET");
    }

    [Fact]
    public async Task The_read_tools_give_the_data_of_the_host_page_and_no_stored_secret_ever_appears_in_an_answer()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, settings: McpEnv);
        await using var r = await RigAsync(db, app);
        // gespeicherter Login mit Passwort, und ein Host, der ein Geheimnis in einem Namen und einer Beschreibung mitbringt
        var loginUser = "geheimer-benutzer"; var loginPassword = "Sup3rS3cretPw!xyz";
        var put = await r.Http.SendAsync(PutJson($"/api/hosts/{r.Host}/login", new { user = loginUser, password = loginPassword }, r.Cookie), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        r.Agent.HostReplies["/v1/host/docker"] = (200, """{"available":true,"running":1,"total":1,"containers":[{"id":"abcdef123456","name":"api_key=sk-live-1234567890abcdef1234","image":"registry.example/token-service:1.4","state":"running","status":"Up 2 hours"}],"truncated":false}""");
        r.Agent.HostReplies["/v1/host/services"] = (200, """{"state":"degraded","count":1,"failed":[{"unit":"db.service","sub":"failed","description":"password: hunter2hunter2 for the database"}]}""");
        await McpOn(r.Http, r.Cookie);
        var (_, key) = await McpClientFor(r.App, r.Http, r.Cookie, "Claude Code", (r.Host, "read"));

        var answers = new List<string>();
        var hostName = (await HostJson(r.Http, r.Cookie, r.Host)).GetProperty("name").GetString()!;
        var status = await McpTool(r.Http, key, "host_status", new { host = hostName.ToUpperInvariant() });      // Name ohne Beachtung der Gross- und Kleinschreibung
        Assert.Equal("srv-01", status.ToolJson.GetProperty("info").GetProperty("hostname").GetString());
        Assert.Equal(66.7, status.ToolJson.GetProperty("info").GetProperty("disks")[0].GetProperty("percent").GetDouble());
        var updates = await McpTool(r.Http, key, "host_updates", new { host = r.Host });
        Assert.Equal(1, updates.ToolJson.GetProperty("updates").GetProperty("security").GetInt32());
        var services = await McpTool(r.Http, key, "host_services", new { host = r.Host });
        var docker = await McpTool(r.Http, key, "host_docker", new { host = r.Host });
        var history = await McpTool(r.Http, key, "host_history", new { host = r.Host, limit = 5 });
        var alerts = await McpTool(r.Http, key, "alerts_recent");
        var hostsList = await McpTool(r.Http, key, "hosts_list");
        Assert.Equal("online", hostsList.ToolJson.GetProperty("hosts")[0].GetProperty("state").GetString());
        Assert.Contains("sysinfo", hostsList.ToolJson.GetProperty("hosts")[0].GetProperty("caps").EnumerateArray().Select(x => x.GetString()));
        foreach (var a in new[] { status, updates, services, docker, history, alerts, hostsList }) answers.Add(a.Raw);
        answers.Add((await McpPost(r.Http, key, new { jsonrpc = "2.0", id = 2, method = "tools/list" })).Raw);

        var all = string.Join('\n', answers);
        foreach (var secret in new[] { loginPassword, loginUser, McpSecretKey, key, "sk-live-1234567890abcdef1234", "hunter2hunter2", "jos_mcp_" })
            Assert.DoesNotContain(secret, all);
        Assert.Contains("[removed]", docker.Raw);                              // das Geheimnis im Namen wurde herausgeschnitten ...
        Assert.Contains("token-service:1.4", docker.ToolText);                 // ... das Abbild, das nur so heisst, nicht
        Assert.Contains("[removed]", services.Raw);
        // der Agent wurde nur nach den festen Pfaden gefragt
        Assert.All(r.Agent.Requests, q => Assert.StartsWith("/v1/host/", q.Path));
    }

    [Fact]
    public async Task Every_call_is_written_to_the_history_with_client_tool_host_and_code_and_never_with_content()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, settings: McpEnv);
        await using var r = await RigAsync(db, app);
        await McpOn(r.Http, r.Cookie);
        var (_, key) = await McpClientFor(r.App, r.Http, r.Cookie, "Claude Code", (r.Host, "read"));

        await McpPost(r.Http, key, new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        var hostName = (await HostJson(r.Http, r.Cookie, r.Host)).GetProperty("name").GetString()!;
        await McpTool(r.Http, key, "host_status", new { host = r.Host });
        await McpTool(r.Http, key, "host_docker", new { host = "Nicht-Da-Passwort-Wert-xyz" });
        await McpTool(r.Http, key, "gibt_es_nicht");
        var rows = await db.ScalarAsync<string>("select string_agg(client_name || '|' || tool || '|' || coalesce(host, '-') || '|' || result, E'\\n' order by id) from mcp_audit");
        Assert.Contains("über die KI-App: Claude Code|tools/list|-|ok", rows);
        Assert.Contains($"über die KI-App: Claude Code|host_status|{hostName}|ok", rows);
        Assert.Contains("über die KI-App: Claude Code|host_docker|-|host_not_found", rows);        // nicht der Name aus dem Aufruf
        Assert.Contains("über die KI-App: Claude Code|unknown|-|unknown_tool", rows);
        Assert.DoesNotContain("Nicht-Da-Passwort-Wert-xyz", rows);
        Assert.DoesNotContain("gibt_es_nicht", rows);
        Assert.DoesNotContain(key.Split('~')[0], rows);
        Assert.DoesNotContain("srv-01", rows);                                  // kein Inhalt der Antwort
        // die Einstellungen zeigen die Aufrufe
        var calls = await Json(await McpAdmin(r.Http, r.Cookie, HttpMethod.Get, "/api/mcp/calls?limit=10"));
        Assert.Equal("unknown", calls.GetProperty("calls")[0].GetProperty("tool").GetString());
        // der Sicherheitsverlauf (nur 500 Eintraege) bleibt Aenderungen vorbehalten: Aufrufe landen dort nicht
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from security_audit where event = 'mcp.call'"));
    }

    [Fact]
    public async Task The_settings_of_MCP_need_a_session_and_the_second_factor_and_a_client_cannot_reach_them()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, settings: McpEnv);
        await using var r = await RigAsync(db, app);
        foreach (var (method, url) in new[] { (HttpMethod.Get, "/api/mcp"), (HttpMethod.Get, "/api/mcp/calls"), (HttpMethod.Put, "/api/mcp/enabled"), (HttpMethod.Post, "/api/mcp/clients"),
                                              (HttpMethod.Put, $"/api/mcp/clients/{Guid.NewGuid()}"), (HttpMethod.Put, $"/api/mcp/clients/{Guid.NewGuid()}/active"), (HttpMethod.Post, $"/api/mcp/clients/{Guid.NewGuid()}/key"), (HttpMethod.Delete, $"/api/mcp/clients/{Guid.NewGuid()}") })
        {
            var req = new HttpRequestMessage(method, url) { Content = method == HttpMethod.Get || method == HttpMethod.Delete ? null : JsonContent.Create(new { }) };
            if (method != HttpMethod.Get) { req.Headers.Add("X-JulOS", "1"); req.Headers.Add("Origin", "http://localhost"); }
            Assert.Equal(HttpStatusCode.Unauthorized, (await r.Http.SendAsync(req, TestContext.Current.CancellationToken)).StatusCode);
        }
        foreach (var (m, p) in new[] { ("PUT", "/api/mcp/enabled"), ("POST", "/api/mcp/clients"), ("PUT", "/api/mcp/clients/x"), ("PUT", "/api/mcp/clients/x/active"), ("POST", "/api/mcp/clients/x/key"), ("DELETE", "/api/mcp/clients/x") })
            Assert.True(StepUpPolicy.Requires(m, p), m + " " + p);
        Assert.False(StepUpPolicy.Requires("GET", "/api/mcp"));
        // eine Aenderung nach Ablauf der Freigabe wird abgelehnt (die Tabelle ist auch ausgefuehrt, nicht nur gelistet)
        await db.ExecAsync("update sessions set step_up_until = now() - interval '1 hour', step_up_once = false");
        var stale = await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, "/api/mcp/enabled", new { enabled = true });
        Assert.Equal(HttpStatusCode.Forbidden, stale.StatusCode);
        Assert.Equal("step_up_required", (await Json(stale)).GetProperty("code").GetString());
    }

    [Fact]
    public async Task One_user_sees_nothing_of_the_clients_hosts_and_calls_of_another()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, settings: McpEnv);
        await using var r = await RigAsync(db, app);
        await McpOn(r.Http, r.Cookie);
        var (idA, keyA) = await McpClientFor(r.App, r.Http, r.Cookie, "Claude Code", (r.Host, "read"));
        await McpTool(r.Http, keyA, "host_status", new { host = r.Host });                      // ein Aufruf von A im Verlauf

        // ein zweiter Benutzer mit eigener Sitzung (frische Freigabe) und eigenem Host
        var other = await db.ScalarAsync<Guid>("insert into users (name, password_hash, totp_secret, totp_confirmed) values ('fremd', 'x', 'x', true) returning id");
        var token = await app.Services.GetRequiredService<SessionStore>().CreateAsync(other, null, null, TestContext.Current.CancellationToken, stepUpUntil: DateTimeOffset.UtcNow.AddMinutes(10));
        var cookieB = "julos_sid=" + token;
        var hostB = await SecondHost(r.Http, cookieB, "Host von B");

        var state = await Json(await McpAdmin(r.Http, cookieB, HttpMethod.Get, "/api/mcp"));
        Assert.Equal(0, state.GetProperty("clients").GetArrayLength());                          // keine Zugaenge von A
        Assert.DoesNotContain("Mein", state.GetProperty("hosts").ToString());                    // keine Hosts von A
        var calls = await Json(await McpAdmin(r.Http, cookieB, HttpMethod.Get, "/api/mcp/calls"));
        Assert.Equal(0, calls.GetProperty("calls").GetArrayLength());                            // keine Aufrufe von A
        Assert.True((await Json(await McpAdmin(r.Http, r.Cookie, HttpMethod.Get, "/api/mcp/calls"))).GetProperty("calls").GetArrayLength() > 0);

        // ändern, sperren, neu verschluesseln, loeschen: 404, und A merkt nichts davon
        Assert.Equal(HttpStatusCode.NotFound, (await McpAdmin(r.Http, cookieB, HttpMethod.Put, $"/api/mcp/clients/{idA}", new { hosts = Array.Empty<object>() })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await McpAdmin(r.Http, cookieB, HttpMethod.Put, $"/api/mcp/clients/{idA}/active", new { active = false })).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await McpAdmin(r.Http, cookieB, HttpMethod.Post, $"/api/mcp/clients/{idA}/key")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await McpAdmin(r.Http, cookieB, HttpMethod.Delete, $"/api/mcp/clients/{idA}")).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await McpTool(r.Http, keyA, "hosts_list")).Status);        // der Schluessel von A gilt noch, der Zugang ist unveraendert
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from mcp_clients where name = 'über die KI-App: Claude Code' and user_id <> $1 and active", other));

        // einen Host von A kann B keinem Zugang geben (unknown_host), einen eigenen schon
        var (idB, keyB) = await McpClientForUser(other, r.App, r.Http, cookieB, "Claude Code", (hostB, "read"));
        var steal = await McpAdmin(r.Http, cookieB, HttpMethod.Put, $"/api/mcp/clients/{idB}", new { hosts = new[] { new { host = r.Host, level = "read" } } });
        Assert.Equal(HttpStatusCode.BadRequest, steal.StatusCode);
        Assert.Equal("unknown_host", (await Json(steal)).GetProperty("code").GetString());
        // der Name ist je Benutzer eindeutig: B darf "Claude Code" auch nehmen und erfaehrt an name_taken nichts ueber A
        Assert.Equal(1, (await McpTool(r.Http, keyB, "hosts_list")).ToolJson.GetProperty("hosts").GetArrayLength());
        Assert.True((await McpTool(r.Http, keyB, "host_status", new { host = r.Host })).IsToolError);   // der Schluessel von B oeffnet den Host von A nicht
        // die Grenze der Zugaenge gilt je Benutzer: ist A voll, kann B weiter einen neuen Client anlegen lassen
        await db.ExecAsync("insert into mcp_clients (user_id, name, via_app_id, via_client) select (select id from users where name <> 'fremd'), 'c' || i, (select id from ai_apps order by created_at limit 1), 'v' || i from generate_series(1, 60) i");
        var full = await McpPost(r.Http, keyA, new { jsonrpc = "2.0", id = 1, method = "tools/list" });          // der bekannte Client geht weiter
        Assert.Equal(HttpStatusCode.OK, full.Status);
        var more = await ToolPost(r.Http, keyA.Split('~')[0], "neuer-client", "Neu", new { jsonrpc = "2.0", id = 1, method = "tools/list" });
        Assert.Equal("too_many", more.ErrorCode);
        var (_, keyB2) = await McpClientForUser(other, r.App, r.Http, cookieB, "Zweiter", (hostB, "read"));
        Assert.Equal(HttpStatusCode.OK, (await McpTool(r.Http, keyB2, "hosts_list")).Status);

        // der Verlauf wird je Benutzer gekuerzt: viele Zeilen von B lassen die von A stehen
        var aRows = await db.ScalarAsync<long>("select count(*) from mcp_audit where user_id <> $1", other);
        await db.ExecAsync("insert into mcp_audit (user_id, client_name, tool, result) select $1, 'x', 't', 'ok' from generate_series(1, 2100)", other);
        await McpTool(r.Http, keyB, "hosts_list");
        Assert.Equal(McpAuditStore.Keep, await db.ScalarAsync<long>("select count(*) from mcp_audit where user_id = $1", other));
        Assert.Equal(aRows, await db.ScalarAsync<long>("select count(*) from mcp_audit where user_id <> $1", other));
    }

    [Fact]
    public async Task Without_a_history_entry_no_host_data_leaves_the_gate_but_initialize_still_answers()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, settings: McpEnv);
        await using var r = await RigAsync(db, app);
        await McpOn(r.Http, r.Cookie);
        var (_, key) = await McpClientFor(r.App, r.Http, r.Cookie, "Claude Code", (r.Host, "read"));
        Assert.Equal(HttpStatusCode.OK, (await McpTool(r.Http, key, "host_status", new { host = r.Host })).Status);

        await db.ExecAsync("alter table mcp_audit rename to mcp_audit_weg");                       // das Schreiben des Verlaufs schlaegt jetzt fehl
        var failed = await McpTool(r.Http, key, "host_status", new { host = r.Host });
        Assert.True(failed.IsToolError);
        Assert.Equal("internal_error", failed.ToolJson.GetProperty("error").GetString());
        Assert.DoesNotContain("srv-01", failed.Raw);                                               // keine Daten des Hosts
        Assert.DoesNotContain("srv-01", (await McpTool(r.Http, key, "hosts_list")).Raw + (await McpTool(r.Http, key, "host_docker", new { host = r.Host })).Raw);
        Assert.Equal(HttpStatusCode.OK, (await McpPost(r.Http, key, new { jsonrpc = "2.0", id = 1, method = "tools/list" })).Status);   // dort stehen keine Daten eines Hosts
    }

    [Fact]
    public void Redaction_cuts_what_looks_like_a_password_token_or_key_and_leaves_ordinary_names_alone()
    {
        foreach (var secret in new[]
        {
            "password=hunter2", "PASSWORD: hunter2", "--api-key=abcd1234efgh", "\"token\":\"abc123xyz\"", "Authorization: Bearer abcdefgh12345678", "postgres://user:geheim@db:5432/x",
            "-----BEGIN OPENSSH PRIVATE KEY-----\nabc\n-----END OPENSSH PRIVATE KEY-----", "sk-abcdefghijklmnop1234", "ghp_abcdefghijklmnopqrstuvwx", "jos_mcp_abcdefghijklmnopqrstuvwxyz",
            "eyJhbGciOiJIUzI1NiJ9.eyJzdWIiOiIxMjM0NTY3ODkwIn0.abcdefghijkl", "0123456789abcdef0123456789abcdef01234567", "dGhpcyBpcyBhIHNlY3JldCBrZXkgZm9yIHRlc3Rpbmcgb25seQ0aB1",
        })
        {
            var clean = McpRedact.Clean("x " + secret + " y");
            Assert.Contains(McpRedact.Mark, clean);
            Assert.DoesNotContain("hunter2", clean); Assert.DoesNotContain("abc123xyz", clean); Assert.DoesNotContain("geheim", clean); Assert.DoesNotContain("abcdefghijklmnop", clean);
            Assert.DoesNotContain("0123456789abcdef", clean); Assert.DoesNotContain("dGhpcyBpcyBh", clean);
        }
        foreach (var plain in new[] { "nginx:1.27", "registry.example/password-manager:latest", "token-service", "libc6", "linux-image-6.12.0-amd64", "Up 2 hours (healthy)", "a-container-with-a-rather-long-name-but-only-lowercase-and-dashes", "192.0.2.10", "web.service" })
            Assert.Equal(plain, McpRedact.Clean(plain));
        // JSON: Werte werden gereinigt, Zahlen und Wahrheitswerte bleiben
        Assert.Equal("""{"a":"secret=[removed]","n":5,"b":true,"l":["ok","token: [removed]"]}""", McpRedact.Json(JsonDocument.Parse("""{"a":"secret=1","n":5,"b":true,"l":["ok","token: abc"]}""").RootElement));
    }
}
