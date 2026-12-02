using System.Collections.Concurrent;
using System.Net;
using System.Net.WebSockets;
using System.Text;
using System.Text.Json;
using JulOS.Backend.Logic;
using JulOS.Frontend.Auth;
using JulOS.Integrations;
using JulOS.Integrations.Ssh;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace JulOS.Backend.Tests;

/// <summary>
/// Geteiltes Terminal fuer KI-Agenten (docs/MCP-TERMINAL.md): durch die echte Middleware, die Datenbank und das echte Relay, mit einer SSH-Sitzung im Speicher. Sicherheitskritisch, darum
/// automatisch: ohne Teilen kein Zugriff, ein fremder Zugang bekommt "nicht gefunden", das Teilen endet bei jeder Bedingung, keine Eingabe bei einer Passwortabfrage, der Bildschirm wird
/// gereinigt, kein Werkzeug oeffnet oder verlaengert, und der Verlauf haelt nie einen Text.
/// </summary>
public sealed partial class AgentLinkTests
{
    private sealed class FakeSsh
    {
        private readonly List<FakeSshSession> _made = [];
        public FakeSshSession Next() { var f = new FakeSshSession(); lock (_made) _made.Add(f); return f; }
        public int Count { get { lock (_made) return _made.Count; } }
        public FakeSshSession Last { get { lock (_made) return _made[^1]; } }
    }

    /// <summary>Die Uhr des Servers, die der Test vorstellen kann (Ablauf des Teilens); alles andere laeuft mit der echten Zeit.</summary>
    private sealed class ShiftTime : TimeProvider
    {
        public TimeSpan Offset;
        public override DateTimeOffset GetUtcNow() => System.GetUtcNow() + Offset;
    }

    private sealed record TermRig(Server App, HttpClient Http, string Cookie, Guid User, Guid Host, Guid Connection, FakeSsh Ssh, ShiftTime Time) : IAsyncDisposable
    {
        public ValueTask DisposeAsync() => App.DisposeAsync();
    }

    /// <summary>Ein offenes Terminal: der WebSocket der Kachel (ein Leser sammelt alles, was der Server schickt) und die SSH-Sitzung dahinter.</summary>
    private sealed record OpenTerm(WebSocket Ws, FakeSshSession Ssh, ConcurrentQueue<byte[]> FromServer, string Sid)
    {
        public void Output(string text) => Ssh.Output.Writer.TryWrite(Encoding.UTF8.GetBytes(text));
        public string Typed { get { lock (Ssh.Written) return string.Concat(Ssh.Written.Select(b => Encoding.UTF8.GetString(b))); } }
        public IEnumerable<JsonElement> ShareMessages => FromServer.Where(m => m[0] == SshProtocol.FromShare).Select(m => JsonDocument.Parse(m.AsMemory(1)).RootElement.Clone());
    }

    private static async Task<TermRig> TermRigAsync(TestDb db)
    {
        var ssh = new FakeSsh();
        var time = new ShiftTime();
        var app = new Server(db, s =>
        {
            s.AddSingleton<TimeProvider>(time);
            s.AddSingleton(sp => new SshRelay(NullLogger<SshRelay>.Instance, ssh.Next, registry: sp.GetRequiredService<SessionRegistry>(), live: sp.GetRequiredService<LiveTerminals>()));
        }, McpEnv);
        var c = app.Http();
        var (cookie, user) = await SignedInAsync(c, db);
        var conn = await ConnectionOf(db, user, "Server", "terminal");
        await McpOn(c, cookie);
        return new TermRig(app, c, cookie, user, HostOfConnection[conn], conn, ssh, time);
    }

    private static async Task<OpenTerm> OpenTermAsync(TermRig r, string sid, Guid? connection = null)
    {
        var t = await r.Http.SendAsync(Post("/api/remote/ticket", new { connection = connection ?? r.Connection, password = "x", sid, cols = 80, rows = 24 }, r.Cookie), TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.OK, t.StatusCode);
        var ticket = (await Json(t)).GetProperty("ticket").GetString()!;
        var before = r.Ssh.Count;
        var client = r.App.Server.CreateWebSocketClient();
        client.ConfigureRequest = q => { q.Headers["Cookie"] = r.Cookie; q.Headers["Origin"] = "http://localhost"; };
        var ws = await client.ConnectAsync(new Uri("ws://localhost/api/remote/ssh?ticket=" + ticket), TestContext.Current.CancellationToken);
        var queue = new ConcurrentQueue<byte[]>();
        _ = Task.Run(async () =>
        {
            var buf = new byte[70000];
            try { while (ws.State == WebSocketState.Open) { var m = await ws.ReceiveAsync(buf, CancellationToken.None); if (m.MessageType == WebSocketMessageType.Close) break; queue.Enqueue(buf[..m.Count]); } }
            catch (Exception) { /* Leitung zu */ }
        });
        await Eventually(() => queue.Any(m => m[0] == SshProtocol.FromReady) && r.Ssh.Count > before);
        await Eventually(() => r.App.Services.GetRequiredService<LiveTerminals>().Find(r.User, SessionRegistry.SlotOf(r.User, connection ?? r.Connection, sid)) is not null);
        return new OpenTerm(ws, r.Ssh.Last, queue, sid);
    }

    private static async Task<(HttpStatusCode Status, JsonElement Body)> ShareAsync(TermRig r, OpenTerm t, Guid client, int minutes = 60, Guid? connection = null)
    {
        var res = await McpAdmin(r.Http, r.Cookie, HttpMethod.Post, "/api/mcp/terminals", new { connection = connection ?? r.Connection, sid = t.Sid, client, minutes });
        var raw = await res.Content.ReadAsStringAsync(TestContext.Current.CancellationToken);
        return (res.StatusCode, raw.Length > 0 ? JsonDocument.Parse(raw).RootElement.Clone() : default);
    }

    private static async Task<string> SharedIdAsync(TermRig r, OpenTerm t, Guid client)
    {
        var (status, body) = await ShareAsync(r, t, client);
        Assert.Equal(HttpStatusCode.Created, status);
        return body.GetProperty("id").GetString()!;
    }

    private static async Task<JsonElement> TerminalsOf(TermRig r, string key) => (await McpTool(r.Http, key, "terminals_list")).ToolJson.GetProperty("terminals");

    private static async Task<string> ScreenText(TermRig r, string key, string id)
    {
        var read = await McpTool(r.Http, key, "terminal_read", new { terminal = id, mode = "screen" });
        return read.IsToolError ? "" : string.Join('\n', read.ToolJson.GetProperty("lines").EnumerateArray().Select(l => l.GetString()));
    }

    private static async Task<long> AuditCount(TestDb db, string evt, string detailPart) =>
        await db.ScalarAsync<long>("select count(*) from security_audit where event = $1 and detail like $2", evt, "%" + detailPart + "%");

    [Fact]
    public async Task Without_sharing_there_is_no_terminal_and_a_terminal_shared_with_A_is_not_found_for_B()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await TermRigAsync(db);
        var (a, keyA) = await McpClientFor(r.App, r.Http, r.Cookie, "Claude Code", (r.Host, "read"));
        var (_, keyB) = await McpClientFor(r.App, r.Http, r.Cookie, "Anderer Agent", (r.Host, "read"));
        var t = await OpenTermAsync(r, "tile-one-123");
        t.Output("geheime-ausgabe-vor-dem-teilen\r\n$ ");
        await Eventually(() => t.FromServer.Any(m => m[0] == SshProtocol.FromShellData && Encoding.UTF8.GetString(m).Contains("geheime-ausgabe")));

        // offen, aber nicht geteilt: nichts zu sehen, nichts zu tippen
        Assert.Equal(0, (await TerminalsOf(r, keyA)).GetArrayLength());
        var guess = await McpTool(r.Http, keyA, "terminal_read", new { terminal = "term_000000000000" });
        Assert.Equal("terminal_not_found", guess.ToolJson.GetProperty("error").GetString());
        Assert.Equal("terminal_not_found", (await McpTool(r.Http, keyA, "terminal_send", new { terminal = "term_000000000000", text = "id\n" })).ToolJson.GetProperty("error").GetString());
        Assert.DoesNotContain("id", t.Typed);

        var id = await SharedIdAsync(r, t, a);
        Assert.Equal(1, (await TerminalsOf(r, keyA)).GetArrayLength());
        Assert.Equal(0, (await TerminalsOf(r, keyB)).GetArrayLength());
        foreach (var tool in new[] { "terminal_read", "terminal_send", "terminal_wait" })
        {
            var other = await McpTool(r.Http, keyB, tool, new { terminal = id, text = "id\n", timeout_ms = 200 });
            var none = await McpTool(r.Http, keyB, tool, new { terminal = "term_ffffffffffff", text = "id\n", timeout_ms = 200 });
            Assert.True(other.IsToolError, tool);
            Assert.Equal(none.ToolText, other.ToolText);              // dieselbe Antwort wie fuer ein Terminal, das es nicht gibt
        }
        Assert.DoesNotContain("id\r", t.Typed);
        // der Bildschirm sieht nur, was ab dem Teilen kam; das Programm wurde zum Neuzeichnen kurz verkleinert und wieder vergroessert
        Assert.DoesNotContain("geheime-ausgabe-vor-dem-teilen", await ScreenText(r, keyA, id));
        await Eventually(() => { lock (t.Ssh.Resizes) return t.Ssh.Resizes.Count >= 2 && t.Ssh.Resizes[^1] == (80, 24) && t.Ssh.Resizes[^2] == (80, 23); });
        // die Kachel hat die Marke bekommen: Zugang und Ende, kein Schluessel
        await Eventually(() => t.ShareMessages.Any(m => m.GetProperty("on").GetInt32() == 1 && m.GetProperty("client").GetString() == "über die KI-App: Claude Code"));
        Assert.DoesNotContain(t.FromServer, m => Encoding.UTF8.GetString(m).Contains(keyA));
    }

    [Fact]
    public async Task The_agent_reads_screen_new_and_scrollback_types_keys_waits_and_every_secret_on_screen_is_removed()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await TermRigAsync(db);
        var (a, key) = await McpClientFor(r.App, r.Http, r.Cookie, "Claude Code", (r.Host, "read"));
        var t = await OpenTermAsync(r, "tile-two-1234");
        var id = await SharedIdAsync(r, t, a);

        t.Output("\x1b[32mexport API_TOKEN=Abc123geheimXyz789\x1b[0m\r\npostgres://app:s3cr3t-pw@db/x\r\n-----BEGIN OPENSSH PRIVATE KEY-----\r\nAAAAB3NzaC1\r\n-----END OPENSSH PRIVATE KEY-----\r\n$ ");
        await Eventually(async () => (await ScreenText(r, key, id)).Contains("$"));
        var screen = await McpTool(r.Http, key, "terminal_read", new { terminal = id });
        var scroll = await McpTool(r.Http, key, "terminal_read", new { terminal = id, mode = "scrollback", lines = 50 });
        var fresh = await McpTool(r.Http, key, "terminal_read", new { terminal = id, mode = "new" });
        foreach (var answer in new[] { screen, scroll, fresh })
        {
            Assert.False(answer.IsToolError, answer.Raw);
            foreach (var secret in new[] { "Abc123geheimXyz789", "s3cr3t-pw", "AAAAB3NzaC1", "\u001b[32m" }) Assert.DoesNotContain(secret, answer.ToolText);
            Assert.Contains(McpRedact.Mark, answer.ToolText);
        }
        Assert.Equal(80, screen.ToolJson.GetProperty("cols").GetInt32());
        Assert.Equal(6, screen.ToolJson.GetProperty("cursor").GetProperty("row").GetInt32());
        Assert.Equal(5, fresh.ToolJson.GetProperty("lines").GetArrayLength());
        Assert.Equal("$", fresh.ToolJson.GetProperty("current").GetString());
        Assert.Equal(0, (await McpTool(r.Http, key, "terminal_read", new { terminal = id, mode = "new" })).ToolJson.GetProperty("lines").GetArrayLength());   // schon gelesen

        // tippen: Text (ein Zeilenumbruch ist Enter) und benannte Tasten, so wie die Kachel sie schickt
        var sent = await McpTool(r.Http, key, "terminal_send", new { terminal = id, text = "docker ps\n", keys = new[] { "Ctrl+C", "Up", "Enter" } });
        Assert.False(sent.IsToolError, sent.Raw);
        await Eventually(() => t.Typed.Contains("docker ps\r\x03\x1b[A\r"));
        Assert.Equal("bad_args", (await McpTool(r.Http, key, "terminal_send", new { terminal = id, keys = new[] { "Hyper+Q" } })).ToolJson.GetProperty("error").GetString());
        Assert.Equal("bad_args", (await McpTool(r.Http, key, "terminal_send", new { terminal = id, text = new string('x', McpRules.MaxTerminalText + 1) })).ToolJson.GetProperty("error").GetString());

        // warten: bis ein Text in neuer Ausgabe steht, bis es still ist, oder bis zur Frist
        var wait = McpTool(r.Http, key, "terminal_wait", new { terminal = id, until = "done-0", timeout_ms = 10000 });
        await Task.Delay(150, TestContext.Current.CancellationToken);
        t.Output("CONTAINER ID   IMAGE\r\nabc   nginx\r\ndone-0\r\n$ ");
        var waited = await wait;
        Assert.Equal("until", waited.ToolJson.GetProperty("reason").GetString());
        Assert.Contains("done-0", waited.ToolText);
        var quiet = await McpTool(r.Http, key, "terminal_wait", new { terminal = id, quiet_ms = 200, timeout_ms = 5000 });
        Assert.Equal("quiet", quiet.ToolJson.GetProperty("reason").GetString());
        var timeout = await McpTool(r.Http, key, "terminal_wait", new { terminal = id, until = "kommt-nie", timeout_ms = 300 });
        Assert.Equal("timeout", timeout.ToolJson.GetProperty("reason").GetString());

        // ein Vollbildprogramm (htop) liest der Agent als Bildschirm, mit Pfeilen im Anwendungsmodus
        t.Output("\x1b[?1049h\x1b[?1h\x1b[H\x1b[2J  CPU[||||   12.0%]\x1b[24;1HF1Help  F10Quit");
        await Eventually(async () => (await ScreenText(r, key, id)).Contains("F10Quit"));
        var htop = await McpTool(r.Http, key, "terminal_read", new { terminal = id });
        Assert.True(htop.ToolJson.GetProperty("alternate").GetBoolean());
        Assert.Equal("  CPU[||||   12.0%]", htop.ToolJson.GetProperty("lines")[0].GetString());
        await McpTool(r.Http, key, "terminal_send", new { terminal = id, keys = new[] { "Down", "F10" } });
        await Eventually(() => t.Typed.EndsWith("\x1bOB\x1b[21~"));
    }

    [Fact]
    public async Task Nothing_is_typed_while_a_password_prompt_is_on_screen()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await TermRigAsync(db);
        var (a, key) = await McpClientFor(r.App, r.Http, r.Cookie, "Claude Code", (r.Host, "read"));
        var t = await OpenTermAsync(r, "tile-pass-123");
        var id = await SharedIdAsync(r, t, a);

        t.Output("$ sudo docker ps\r\n[sudo] password for tester: ");
        await Eventually(async () => (await ScreenText(r, key, id)).Contains("password for tester"));
        var typedBefore = t.Typed;
        foreach (var args in new object[] { new { terminal = id, text = "hunter2\n" }, new { terminal = id, keys = new[] { "Enter" } }, new { terminal = id, keys = new[] { "Ctrl+C" } } })
        {
            var refused = await McpTool(r.Http, key, "terminal_send", args);
            Assert.True(refused.IsToolError);
            Assert.Equal("password_prompt", refused.ToolJson.GetProperty("error").GetString());
        }
        Assert.Equal(typedBefore, t.Typed);                                          // kein Byte ging an die Shell
        Assert.True((await McpTool(r.Http, key, "terminal_read", new { terminal = id })).ToolJson.GetProperty("passwordPrompt").GetBoolean());

        // der Besitzer tippt in der Kachel; danach geht es weiter
        t.Output("\r\nCONTAINER ID\r\n$ ");
        await Eventually(async () => (await ScreenText(r, key, id)).Contains("CONTAINER"));
        Assert.False((await McpTool(r.Http, key, "terminal_send", new { terminal = id, text = "ls\n" })).IsToolError);
        Assert.Equal("password_prompt", (await db.ScalarAsync<string>("select result from mcp_audit where tool = 'terminal_send' order by id limit 1")));
    }

    [Fact]
    public async Task Sharing_ends_with_the_button_the_tile_the_client_its_host_the_switch_and_the_time()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await TermRigAsync(db);
        var (a, key) = await McpClientFor(r.App, r.Http, r.Cookie, "Claude Code", (r.Host, "read"));
        async Task Gone(string id) => await Eventually(async () => (await McpTool(r.Http, key, "terminal_read", new { terminal = id })).ToolText.Contains("terminal_not_found"));

        // 1. der Knopf "Teilen beenden" (ohne zweiten Faktor: beenden muss sofort gehen)
        var t1 = await OpenTermAsync(r, "tile-end-0001");
        var id = await SharedIdAsync(r, t1, a);
        await db.ExecAsync("update sessions set step_up_until = now() - interval '1 hour', step_up_once = false");
        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Delete, $"/api/mcp/terminals/{id}")).StatusCode);
        await Gone(id);
        await Eventually(() => t1.ShareMessages.Any(m => m.GetProperty("on").GetInt32() == 0 && m.GetProperty("reason").GetString() == "owner"));
        Assert.Equal(HttpStatusCode.Forbidden, (await ShareAsync(r, t1, a)).Status);         // teilen verlangt dagegen immer die frische Freigabe
        await db.ExecAsync("update sessions set step_up_until = now() + interval '1 hour'");

        // 2. die Kachel schliesst (die Verbindung endet)
        id = await SharedIdAsync(r, t1, a);
        await t1.Ws.CloseOutputAsync(WebSocketCloseStatus.NormalClosure, null, TestContext.Current.CancellationToken);
        await Gone(id);
        await Eventually(async () => await AuditCount(db, "mcp.terminal.end", "closed") == 1);

        // 3. die Shell endet (exit)
        var t2 = await OpenTermAsync(r, "tile-end-0002");
        id = await SharedIdAsync(r, t2, a);
        t2.Ssh.Output.Writer.Complete();
        await Gone(id);

        // 4. der Zugang wird gesperrt (und entsperrt: das Teilen kommt nicht von selbst zurueck)
        var t3 = await OpenTermAsync(r, "tile-end-0003");
        id = await SharedIdAsync(r, t3, a);
        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, $"/api/mcp/clients/{a}/active", new { active = false })).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, $"/api/mcp/clients/{a}/active", new { active = true })).StatusCode);
        await Gone(id);
        Assert.Equal(1, await AuditCount(db, "mcp.terminal.end", "blocked"));

        // 5. dem Zugang wird der Host entzogen
        id = await SharedIdAsync(r, t3, a);
        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, $"/api/mcp/clients/{a}", new { name = "Claude Code", hosts = Array.Empty<object>() })).StatusCode);
        await Gone(id);
        Assert.Equal(1, await AuditCount(db, "mcp.terminal.end", "no_access"));
        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, $"/api/mcp/clients/{a}", new { name = "Claude Code", hosts = new[] { new { host = r.Host, level = "read" } } })).StatusCode);

        // 6. die Zeit ist um (auch ohne Aufruf des Agenten: die Wache beendet es)
        id = await SharedIdAsync(r, t3, a);
        r.Time.Offset = TimeSpan.FromMinutes(61);
        await Eventually(async () => await AuditCount(db, "mcp.terminal.end", "timeout") == 1);
        await Gone(id);
        await Eventually(() => t3.ShareMessages.Any(m => m.TryGetProperty("reason", out var why) && why.GetString() == "timeout"));
        r.Time.Offset = TimeSpan.Zero;

        // 7. der Schalter geht aus
        id = await SharedIdAsync(r, t3, a);
        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, "/api/mcp/enabled", new { enabled = false })).StatusCode);
        Assert.Equal(1, await AuditCount(db, "mcp.terminal.end", "mcp-off"));
        await McpOn(r.Http, r.Cookie);
        await Gone(id);

        // 8. der Zugang wird geloescht
        id = await SharedIdAsync(r, t3, a);
        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Delete, $"/api/mcp/clients/{a}")).StatusCode);
        Assert.Equal(1, await AuditCount(db, "mcp.terminal.end", "deleted"));

        // 9. Abmelden (zuletzt: danach gilt das Cookie nicht mehr)
        var (b, keyB) = await McpClientFor(r.App, r.Http, r.Cookie, "Zweiter", (r.Host, "read"));
        id = await SharedIdAsync(r, t3, b);
        Assert.Equal(1, (await TerminalsOf(r, keyB)).GetArrayLength());
        Assert.Equal(HttpStatusCode.NoContent, (await r.Http.SendAsync(Post("/api/auth/logout", new { }, r.Cookie), TestContext.Current.CancellationToken)).StatusCode);
        Assert.Equal(1, await AuditCount(db, "mcp.terminal.end", "sign-out"));
        Assert.Equal(0, (await TerminalsOf(r, keyB)).GetArrayLength());
        Assert.Equal("terminal_not_found", (await McpTool(r.Http, keyB, "terminal_send", new { terminal = id, text = "x" })).ToolJson.GetProperty("error").GetString());

        // jeder Anfang und jedes Ende steht im Sicherheitsverlauf, mit Zugang und Verbindung
        Assert.Equal(9, await db.ScalarAsync<long>("select count(*) from security_audit where event = 'mcp.terminal.share' and detail like '%Server%'"));
        Assert.Equal(9, await db.ScalarAsync<long>("select count(*) from security_audit where event = 'mcp.terminal.end'"));
    }

    [Fact]
    public async Task Sharing_needs_read_on_the_host_an_open_own_terminal_and_at_most_four_are_shared()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await TermRigAsync(db);
        var (a, _) = await McpClientFor(r.App, r.Http, r.Cookie, "Claude Code", (r.Host, "read"));
        var (noRead, _) = await McpClientFor(r.App, r.Http, r.Cookie, "Ohne Host");
        var t = await OpenTermAsync(r, "tile-rule-001");

        Assert.Equal("no_access", (await ShareAsync(r, t, noRead)).Body.GetProperty("code").GetString());
        Assert.Equal("not_open", (await ShareAsync(r, t with { Sid = "tile-nicht-offen" }, a)).Body.GetProperty("code").GetString());
        Assert.Equal(HttpStatusCode.BadRequest, (await ShareAsync(r, t, a, minutes: 481)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await ShareAsync(r, t, Guid.NewGuid())).Status);
        Assert.Equal(HttpStatusCode.Created, (await ShareAsync(r, t, a)).Status);
        Assert.Equal("already_shared", (await ShareAsync(r, t, a)).Body.GetProperty("code").GetString());

        for (var i = 2; i <= 4; i++) Assert.Equal(HttpStatusCode.Created, (await ShareAsync(r, await OpenTermAsync(r, $"tile-rule-00{i}"), a)).Status);
        Assert.Equal("too_many", (await ShareAsync(r, await OpenTermAsync(r, "tile-rule-005"), a)).Body.GetProperty("code").GetString());

        // eine Desktop-Verbindung ist kein Terminal; ohne Sitzung geht gar nichts
        var desktop = await ConnectionOf(db, r.User, "VM", "desktop");
        Assert.Equal(HttpStatusCode.NotFound, (await ShareAsync(r, t, a, connection: desktop)).Status);
        var anonymous = new HttpRequestMessage(HttpMethod.Post, "/api/mcp/terminals") { Content = System.Net.Http.Json.JsonContent.Create(new { connection = r.Connection, sid = t.Sid, client = a }) };
        anonymous.Headers.Add("X-JulOS", "1"); anonymous.Headers.Add("Origin", "http://localhost");
        Assert.Equal(HttpStatusCode.Unauthorized, (await r.Http.SendAsync(anonymous, TestContext.Current.CancellationToken)).StatusCode);
        Assert.True(StepUpPolicy.Always("POST", "/api/mcp/terminals"));
        Assert.False(StepUpPolicy.Requires("DELETE", "/api/mcp/terminals/term_x"));
    }

    [Fact]
    public async Task No_tool_opens_connects_or_extends_and_the_terminal_tools_have_their_own_limit()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await TermRigAsync(db);
        var (a, key) = await McpClientFor(r.App, r.Http, r.Cookie, "Claude Code", (r.Host, "read"));
        var t = await OpenTermAsync(r, "tile-tools-01");
        var id = await SharedIdAsync(r, t, a);
        var until = (await TerminalsOf(r, key))[0].GetProperty("until").GetDateTimeOffset();

        var tools = (await McpPost(r.Http, key, new { jsonrpc = "2.0", id = 2, method = "tools/list" })).Body.GetProperty("result").GetProperty("tools").EnumerateArray().ToList();
        var terminalTools = tools.Select(x => x.GetProperty("name").GetString()!).Where(n => n.StartsWith("terminal")).Order().ToArray();
        Assert.Equal(["terminal_read", "terminal_send", "terminal_wait", "terminals_list"], terminalTools);
        foreach (var x in tools.Where(x => x.GetProperty("name").GetString()!.StartsWith("terminal")))
        {
            var schema = x.GetProperty("inputSchema");
            Assert.False(schema.GetProperty("additionalProperties").GetBoolean());
            var props = schema.GetProperty("properties").EnumerateObject().Select(p => p.Name).ToArray();
            Assert.DoesNotContain(props, p => p is "host" or "connection" or "minutes" or "until_at" or "client" or "command");
        }
        Assert.False(tools.Single(x => x.GetProperty("name").GetString() == "terminal_send").GetProperty("annotations").GetProperty("readOnlyHint").GetBoolean());
        foreach (var name in new[] { "terminal_open", "terminal_share", "terminal_extend", "terminal_connect", "terminal_close", "terminal_resize", "ssh_connect" })
            Assert.Equal("unknown_tool", (await McpTool(r.Http, key, name, new { terminal = id, host = r.Host })).ErrorCode);
        // ein unbekanntes Feld verlaengert nichts
        await McpTool(r.Http, key, "terminal_read", new { terminal = id, minutes = 480, until = "2099-01-01T00:00:00Z" });
        Assert.Equal(until, (await TerminalsOf(r, key))[0].GetProperty("until").GetDateTimeOffset());

        // 120 Aufrufe je Minute fuer die Terminal-Werkzeuge (tools/list oben zaehlt zu den anderen); danach 429 ohne Eintrag im Verlauf
        var used = 3;
        for (; used < McpRules.TerminalRatePerMinute; used++) Assert.Equal(HttpStatusCode.OK, (await McpTool(r.Http, key, "terminals_list")).Status);
        var limited = await McpTool(r.Http, key, "terminal_read", new { terminal = id });
        Assert.Equal(HttpStatusCode.TooManyRequests, limited.Status);
        Assert.Equal("rate_limited", limited.ErrorCode);
        Assert.Equal(HttpStatusCode.OK, (await McpTool(r.Http, key, "hosts_list")).Status);            // die Lese-Werkzeuge der Hosts haben ihre eigene Grenze
    }

    [Fact]
    public async Task The_history_holds_tool_host_and_code_but_never_typed_text_keys_or_output()
    {
        await using var db = await TestDb.CreateAsync();
        await using var r = await TermRigAsync(db);
        var (a, key) = await McpClientFor(r.App, r.Http, r.Cookie, "Claude Code", (r.Host, "read"));
        var t = await OpenTermAsync(r, "tile-audit-01");
        var id = await SharedIdAsync(r, t, a);

        t.Output("ausgabe-zeile-abc\r\n$ ");
        await Eventually(async () => (await ScreenText(r, key, id)).Contains("ausgabe-zeile-abc"));
        await McpTool(r.Http, key, "terminal_send", new { terminal = id, text = "echo geheimes-kommando-xyz\n", keys = new[] { "Ctrl+D" } });
        await McpTool(r.Http, key, "terminal_wait", new { terminal = id, until = "warte-auf-text-qrs", timeout_ms = 200 });
        await McpTool(r.Http, key, "terminal_read", new { terminal = id, mode = "scrollback" });

        var hostName = (await HostJson(r.Http, r.Cookie, r.Host)).GetProperty("name").GetString()!;
        var rows = await db.ScalarAsync<string>("select string_agg(client_name || '|' || tool || '|' || coalesce(host, '-') || '|' || result, E'\\n' order by id) from mcp_audit");
        Assert.Contains($"über die KI-App: Claude Code|terminal_send|{hostName}|ok", rows);
        Assert.Contains($"über die KI-App: Claude Code|terminal_wait|{hostName}|timeout", rows);
        Assert.Contains($"über die KI-App: Claude Code|terminal_read|{hostName}|ok", rows);
        var everything = rows + "\n" + await db.ScalarAsync<string>("select string_agg(event || ' ' || coalesce(detail, ''), E'\\n') from security_audit");
        foreach (var text in new[] { "geheimes-kommando-xyz", "echo", "Ctrl+D", "ausgabe-zeile-abc", "warte-auf-text-qrs", id, key })
            Assert.DoesNotContain(text, everything);
        Assert.Contains("mcp.terminal.share über die KI-App: Claude Code, Server", everything);
    }
}
