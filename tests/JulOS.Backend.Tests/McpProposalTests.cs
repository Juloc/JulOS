using System.Net;
using System.Net.Http.Json;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Frontend.Auth;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Backend.Tests;

/// <summary>
/// Zugang fuer KI-Agenten, Stufe 2 (docs/MCP-PHASE2.md): ein Agent schlaegt vor, der Besitzer erlaubt. Durch die echte Middleware, die Datenbank und den echten Aktionsdienst, mit einem Fake-Agenten.
/// Geprueft wird nur, was sicherheitskritisch ist: ohne Erlauben laeuft nichts, Erlauben braucht Sitzung und zweiten Faktor, fremde Vorschlaege sind "nicht gefunden", jede Stufe der Bestaetigung bleibt,
/// die Grenzen, der Rechner von JulOS selbst, freie Logs gereinigt, und im Verlauf steht nie eine Ausgabe.
/// </summary>
public sealed partial class AgentLinkTests
{
    private const string DockerRestartDone = """{"ok":true,"container":"web"}""";

    private static async Task<(Guid Id, string Key)> ProposeClient(HostRig r, string name = "Claude Code", string level = "propose", bool logsFree = false)
    {
        var res = await McpAdmin(r.Http, r.Cookie, HttpMethod.Post, "/api/mcp/clients", new { name, hosts = new[] { new { host = r.Host, level, logsFree } } });
        Assert.Equal(HttpStatusCode.Created, res.StatusCode);
        var j = await Json(res);
        return (j.GetProperty("client").GetProperty("id").GetGuid(), j.GetProperty("key").GetString()!);
    }

    private static async Task<Guid> Proposed(HostRig r, string key, string action, string? target = null, string? reason = null)
    {
        var res = await McpTool(r.Http, key, "action_propose", new { host = r.Host, action, target, reason });
        Assert.False(res.IsToolError, res.Raw);
        Assert.Equal("waiting", res.ToolJson.GetProperty("state").GetString());
        return Guid.Parse(res.ToolJson.GetProperty("proposal").GetString()!);
    }

    private static async Task<HttpResponseMessage> Approve(HostRig r, Guid id, object? body = null, string? cookie = null) =>
        await McpAdmin(r.Http, cookie ?? r.Cookie, HttpMethod.Post, $"/api/mcp/proposals/{id}/approve", body ?? new { acknowledged = true });

    private static async Task<McpReply> StateOf(HostRig r, string key, Guid id, Func<string, bool> done)
    {
        McpReply last = null!;
        await Eventually(async () => { last = await McpTool(r.Http, key, "action_state", new { proposal = id }); Assert.True(done(last.ToolJson.GetProperty("state").GetString()!), last.Raw); });
        return last;
    }

    private static Task<string> ProposalState(TestDb db, Guid id) => db.ScalarAsync<string>("select state from mcp_proposals where id = $1", id);

    private static async Task<HostRig> ProposeRigAsync(TestDb db, Server app, string? control = "full")
    {
        var r = await ActionRigAsync(db, app, control);
        r.Agent.OnHost = (m, path, body, progress) => Task.FromResult((200, DockerRestartDone));
        await McpOn(r.Http, r.Cookie);
        return r;
    }

    [Fact]
    public async Task A_read_client_has_no_propose_tools_and_a_propose_client_on_a_host_with_control_read_is_not_permitted()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, settings: McpEnv);
        await using var r = await ProposeRigAsync(db, app, control: "read");
        var (_, readKey) = await ProposeClient(r, "Nur lesen", "read");
        var (_, key) = await ProposeClient(r, "Schlaegt vor");

        var readTools = (await McpPost(r.Http, readKey, new { jsonrpc = "2.0", id = 1, method = "tools/list" })).Body.GetProperty("result").GetProperty("tools").EnumerateArray().Select(t => t.GetProperty("name").GetString()!).ToArray();
        Assert.Equal(McpTools.Order(), readTools.Order());
        var tools = (await McpPost(r.Http, key, new { jsonrpc = "2.0", id = 1, method = "tools/list" })).Body.GetProperty("result").GetProperty("tools");
        Assert.Equal(McpTools.Concat(["action_propose", "action_state", "logs_read"]).Order(), tools.EnumerateArray().Select(t => t.GetProperty("name").GetString()!).Order());
        Assert.Equal("not_permitted", (await McpTool(r.Http, readKey, "action_propose", new { host = r.Host, action = "docker.restart", target = "aaaaaaaaaaaa" })).ToolJson.GetProperty("error").GetString());

        // die Stufe am Host (agents.control) begrenzt, was der Zugang bekommt
        var denied = await McpTool(r.Http, key, "action_propose", new { host = r.Host, action = "docker.restart", target = "aaaaaaaaaaaa" });
        Assert.Equal("not_permitted", denied.ToolJson.GetProperty("error").GetString());
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from mcp_proposals"));
        // "command" bleibt Stufe 3: nicht waehlbar
        Assert.Equal(HttpStatusCode.BadRequest, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Post, "/api/mcp/clients", new { name = "Zu viel", hosts = new[] { new { host = r.Host, level = "command" } } })).StatusCode);
    }

    [Fact]
    public async Task A_proposal_never_runs_without_the_owner_and_then_runs_as_he_started_it_with_the_agent_named_in_the_history()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, settings: McpEnv);
        await using var r = await ProposeRigAsync(db, app);
        var (_, key) = await ProposeClient(r);

        var id = await Proposed(r, key, "docker.restart", "aaaaaaaaaaaa", "Der Container haengt");
        Assert.Equal("waiting", await ProposalState(db, id));
        Assert.Empty(Posts(r.Agent));                                                         // nichts ging an den Agenten
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from alert_log where kind = 'mcp.proposal' and detail = $1", id.ToString()));    // Eintrag in der Liste der Meldungen
        // der Zugang kommt mit seinem Schluessel nicht an die Seite des Besitzers (keine Sitzung), mit keinem Weg
        foreach (var (m, url) in new[] { (HttpMethod.Get, "/api/mcp/proposals"), (HttpMethod.Get, $"/api/mcp/proposals/{id}"), (HttpMethod.Post, $"/api/mcp/proposals/{id}/approve"), (HttpMethod.Post, $"/api/mcp/proposals/{id}/deny") })
        {
            var req = new HttpRequestMessage(m, url);
            req.Headers.Authorization = new System.Net.Http.Headers.AuthenticationHeaderValue("Bearer", key);
            if (m != HttpMethod.Get) { req.Headers.Add("X-JulOS", "1"); req.Headers.Add("Origin", "http://localhost"); }
            Assert.Equal(HttpStatusCode.Unauthorized, (await r.Http.SendAsync(req, TestContext.Current.CancellationToken)).StatusCode);
        }
        Assert.Empty(Posts(r.Agent));
        Assert.Equal("waiting", (await McpTool(r.Http, key, "action_state", new { proposal = id })).ToolJson.GetProperty("state").GetString());

        // der Besitzer sieht den Vorschlag mit dem Text des Agenten und der Stufe, und erlaubt
        var detail = await Json(await McpAdmin(r.Http, r.Cookie, HttpMethod.Get, $"/api/mcp/proposals/{id}"));
        Assert.Equal("Der Container haengt", detail.GetProperty("proposal").GetProperty("reason").GetString());
        Assert.Equal("routine", detail.GetProperty("confirmLevel").GetString());
        var ok = await Approve(r, id);
        Assert.Equal(HttpStatusCode.Accepted, ok.StatusCode);
        var done = await StateOf(r, key, id, s => s is "ok" or "failed");
        Assert.Equal("ok", done.ToolJson.GetProperty("state").GetString());
        Assert.Equal("/v1/host/docker/restart", Assert.Single(Posts(r.Agent)).Path);
        // im Verlauf des Hosts steht der Besitzer als Benutzer und der Agent als Anlass
        Assert.Contains(await Audit(db), x => x.StartsWith("docker.restart started") && x.Contains("via mcp:Claude Code"));
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from security_audit where event = 'mcp.proposal.approve' and detail like '%docker.restart%'"));
    }

    [Fact]
    public async Task Approving_needs_the_second_factor_but_denying_does_not_and_the_proposal_stays_waiting_without_it()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, settings: McpEnv);
        await using var r = await ProposeRigAsync(db, app);
        var (_, key) = await ProposeClient(r);
        var id = await Proposed(r, key, "docker.restart", "aaaaaaaaaaaa");
        Assert.True(StepUpPolicy.Requires("POST", $"/api/mcp/proposals/{id}/approve"));
        Assert.False(StepUpPolicy.Requires("POST", $"/api/mcp/proposals/{id}/deny"));

        await db.ExecAsync("update sessions set step_up_until = now() - interval '1 hour', step_up_once = false");
        var stale = await Approve(r, id);
        Assert.Equal(HttpStatusCode.Forbidden, stale.StatusCode);
        Assert.Equal("step_up_required", (await Json(stale)).GetProperty("code").GetString());
        Assert.Equal("waiting", await ProposalState(db, id));
        Assert.Empty(Posts(r.Agent));
        // Ablehnen geht auch ohne frische Freigabe
        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Post, $"/api/mcp/proposals/{id}/deny")).StatusCode);
        Assert.Equal("denied", await ProposalState(db, id));
        Assert.Equal("denied", (await McpTool(r.Http, key, "action_state", new { proposal = id })).ToolJson.GetProperty("state").GetString());
        Assert.Empty(Posts(r.Agent));
    }

    [Fact]
    public async Task Another_user_gets_404_a_second_approval_is_refused_and_an_expired_proposal_does_not_run()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, settings: McpEnv);
        await using var r = await ProposeRigAsync(db, app);
        var (_, key) = await ProposeClient(r);
        var id = await Proposed(r, key, "docker.restart", "aaaaaaaaaaaa");

        var other = await db.ScalarAsync<Guid>("insert into users (name, password_hash, totp_secret, totp_confirmed) values ('fremd', 'x', 'x', true) returning id");
        var token = await app.Services.GetRequiredService<SessionStore>().CreateAsync(other, null, null, TestContext.Current.CancellationToken, stepUpUntil: DateTimeOffset.UtcNow.AddMinutes(10));
        var cookieB = "julos_sid=" + token;
        Assert.Equal(HttpStatusCode.NotFound, (await Approve(r, id, cookie: cookieB)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await McpAdmin(r.Http, cookieB, HttpMethod.Post, $"/api/mcp/proposals/{id}/deny")).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await McpAdmin(r.Http, cookieB, HttpMethod.Get, $"/api/mcp/proposals/{id}")).StatusCode);
        Assert.Equal(0, (await Json(await McpAdmin(r.Http, cookieB, HttpMethod.Get, "/api/mcp/proposals"))).GetProperty("open").GetArrayLength());
        Assert.Equal("waiting", await ProposalState(db, id));

        Assert.Equal(HttpStatusCode.Accepted, (await Approve(r, id)).StatusCode);
        var again = await Approve(r, id);
        Assert.Equal(HttpStatusCode.Conflict, again.StatusCode);
        Assert.Equal("not_waiting", (await Json(again)).GetProperty("code").GetString());
        await StateOf(r, key, id, s => s is "ok" or "failed");
        Assert.Single(Posts(r.Agent));                                                         // nur ein Lauf

        var late = await Proposed(r, key, "docker.restart", "aaaaaaaaaaaa");
        await db.ExecAsync("update mcp_proposals set expires_at = now() - interval '1 minute' where id = $1", late);
        var expired = await Approve(r, late);
        Assert.Equal(HttpStatusCode.Conflict, expired.StatusCode);
        Assert.Equal("expired", (await Json(expired)).GetProperty("code").GetString());
        Assert.Equal("expired", await ProposalState(db, late));
        Assert.Single(Posts(r.Agent));
    }

    [Fact]
    public async Task A_dangerous_action_needs_the_tick_and_without_it_the_proposal_stays_waiting_for_the_next_tap()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, settings: McpEnv);
        await using var r = await ProposeRigAsync(db, app);
        var (_, key) = await ProposeClient(r);
        var id = await Proposed(r, key, "docker.restart", "bbbbbbbbbbbb");                    // der Container von JulOS selbst: gefaehrlich

        var detail = await Json(await McpAdmin(r.Http, r.Cookie, HttpMethod.Get, $"/api/mcp/proposals/{id}"));
        Assert.Equal("dangerous", detail.GetProperty("confirmLevel").GetString());
        Assert.Equal("check", detail.GetProperty("confirmMode").GetString());
        var no = await Approve(r, id, new { acknowledged = false });
        Assert.Equal(HttpStatusCode.BadRequest, no.StatusCode);
        Assert.Equal("confirm_required", (await Json(no)).GetProperty("code").GetString());
        Assert.Equal("waiting", await ProposalState(db, id));
        Assert.Empty(Posts(r.Agent));
        Assert.Equal(HttpStatusCode.Accepted, (await Approve(r, id, new { acknowledged = true })).StatusCode);
        await StateOf(r, key, id, s => s is "ok" or "failed");
        Assert.Single(Posts(r.Agent));
    }

    [Fact]
    public async Task A_target_outside_the_list_the_limits_and_a_reboot_of_the_machine_of_JulOS_are_refused_when_proposing()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, settings: McpEnv);
        await using var r = await ProposeRigAsync(db, app);
        var (_, key) = await ProposeClient(r);

        Assert.Equal("unknown_target", (await McpTool(r.Http, key, "action_propose", new { host = r.Host, action = "docker.restart", target = "cccccccccccc" })).ToolJson.GetProperty("error").GetString());
        Assert.Equal("unknown_action", (await McpTool(r.Http, key, "action_propose", new { host = r.Host, action = "shell.exec", target = "ls" })).ToolJson.GetProperty("error").GetString());
        Assert.Equal("host_not_found", (await McpTool(r.Http, key, "action_propose", new { host = Guid.NewGuid(), action = "updates.refresh" })).ToolJson.GetProperty("error").GetString());
        // auf dem Rechner, auf dem JulOS laeuft (hier erkennbar am Container), gibt es weder Neustart noch Ausschalten fuer einen Agenten
        Assert.Equal("not_permitted", (await McpTool(r.Http, key, "action_propose", new { host = r.Host, action = "power.reboot" })).ToolJson.GetProperty("error").GetString());
        Assert.Equal("not_permitted", (await McpTool(r.Http, key, "action_propose", new { host = r.Host, action = "power.poweroff" })).ToolJson.GetProperty("error").GetString());
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from mcp_proposals"));
        // ... und die Aktion des Besitzers selbst bleibt davon unberuehrt
        Assert.Equal(HttpStatusCode.OK, (await Prepare(r, "power.reboot")).Status);

        for (var i = 0; i < 5; i++) await Proposed(r, key, "updates.refresh");
        var sixth = await McpTool(r.Http, key, "action_propose", new { host = r.Host, action = "updates.refresh" });
        Assert.Equal("too_many_proposals", sixth.ToolJson.GetProperty("error").GetString());
        Assert.Equal(5, await db.ScalarAsync<long>("select count(*) from mcp_proposals"));
        // die Grenze je Benutzer: 20 wartende, auch ueber mehrere Zugaenge
        await db.ExecAsync("insert into mcp_proposals (user_id, client_name, host_id, host_name, action, state, expires_at) select p.user_id, 'x', p.host_id, 'x', 'updates.refresh', 'waiting', now() + interval '1 hour' from (select user_id, host_id from mcp_proposals limit 1) p, generate_series(1, 15)");
        var (_, key2) = await ProposeClient(r, "Zweiter");
        Assert.Equal("too_many_proposals", (await McpTool(r.Http, key2, "action_propose", new { host = r.Host, action = "updates.refresh" })).ToolJson.GetProperty("error").GetString());
    }

    [Fact]
    public async Task The_state_of_a_proposal_is_only_visible_to_the_client_that_made_it()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, settings: McpEnv);
        await using var r = await ProposeRigAsync(db, app);
        var (_, keyA) = await ProposeClient(r, "A");
        var (_, keyB) = await ProposeClient(r, "B");
        var id = await Proposed(r, keyA, "updates.refresh", reason: "ein Geheimnis: password=hunter2hunter2");
        Assert.Equal("not_found", (await McpTool(r.Http, keyB, "action_state", new { proposal = id })).ToolJson.GetProperty("error").GetString());
        Assert.Equal("not_found", (await McpTool(r.Http, keyA, "action_state", new { proposal = Guid.NewGuid() })).ToolJson.GetProperty("error").GetString());
        Assert.Equal("waiting", (await McpTool(r.Http, keyA, "action_state", new { proposal = id })).ToolJson.GetProperty("state").GetString());
        // die Liste der Meldungen, die ein Zugang lesen darf, zeigt keine Vorschlaege (und der Grund des Agenten wird gereinigt)
        Assert.DoesNotContain("mcp.proposal", (await McpTool(r.Http, keyB, "alerts_recent")).Raw);
        Assert.DoesNotContain("hunter2hunter2", await db.ScalarAsync<string>("select reason from mcp_proposals where id = $1", id));
    }

    [Fact]
    public async Task Logs_are_a_proposal_unless_the_owner_freed_them_for_the_host_and_then_the_lines_come_back_cleaned_and_capped()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, settings: McpEnv);
        await using var r = await ProposeRigAsync(db, app);
        r.Agent.OnHost = (m, path, body, progress) => Task.FromResult((200, """{"ok":true,"unit":"nginx.service","lines":["start ok","db password=hunter2hunter2 geaendert","ende"]}"""));
        var (id, key) = await ProposeClient(r);

        var asked = await McpTool(r.Http, key, "logs_read", new { host = r.Host, target = "nginx.service", lines = 50 });
        Assert.Equal("waiting", asked.ToolJson.GetProperty("state").GetString());
        Assert.Empty(Posts(r.Agent));                                                           // ohne Nachfrage nichts
        Assert.Equal(("logs.unit", 50), (await db.ScalarAsync<string>("select action from mcp_proposals"), await db.ScalarAsync<int>("select lines from mcp_proposals")));

        // frei: ueber die Einstellungen eingeschaltet
        Assert.Equal(HttpStatusCode.NoContent, (await McpAdmin(r.Http, r.Cookie, HttpMethod.Put, $"/api/mcp/clients/{id}", new { name = "Claude Code", hosts = new[] { new { host = r.Host, level = "propose", logsFree = true } } })).StatusCode);
        var free = await McpTool(r.Http, key, "logs_read", new { host = r.Host, target = "nginx.service", lines = 50 });
        Assert.False(free.IsToolError, free.Raw);
        Assert.Equal(3, free.ToolJson.GetProperty("lines").GetArrayLength());
        Assert.DoesNotContain("hunter2hunter2", free.Raw);
        Assert.Contains("[removed]", free.Raw);
        Assert.Equal("/v1/host/logs/unit", Assert.Single(Posts(r.Agent)).Path);
        Assert.Contains(await Audit(db), x => x.StartsWith("logs.unit started") && x.Contains("via mcp:Claude Code"));
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from mcp_proposals"));        // kein neuer Vorschlag
        // ein Zugang mit "lesen" bekommt die freien Logs nie, auch wenn ein Haken in der Datenbank steht
        await db.ExecAsync("update mcp_client_hosts set level = 'read'");
        Assert.Equal("not_permitted", (await McpTool(r.Http, key, "logs_read", new { host = r.Host, target = "nginx.service" })).ToolJson.GetProperty("error").GetString());
    }

    [Fact]
    public async Task Every_path_of_phase_two_is_in_the_call_history_and_no_output_text_is_stored_there_or_in_the_security_history()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db, settings: McpEnv);
        await using var r = await ProposeRigAsync(db, app);
        r.Agent.OnHost = (m, path, body, progress) => Task.FromResult((200, """{"ok":true,"container":"web","output":"AUSGABE-GEHEIM-123","lines":["AUSGABE-GEHEIM-123"]}"""));
        var (_, key) = await ProposeClient(r);

        var id = await Proposed(r, key, "docker.restart", "aaaaaaaaaaaa", "bitte");
        await McpTool(r.Http, key, "action_state", new { proposal = id });
        await McpTool(r.Http, key, "action_propose", new { host = r.Host, action = "docker.restart", target = "cccccccccccc" });
        await McpTool(r.Http, key, "action_state", new { proposal = Guid.NewGuid() });
        Assert.Equal(HttpStatusCode.Accepted, (await Approve(r, id)).StatusCode);
        var done = await StateOf(r, key, id, s => s is "ok" or "failed");
        Assert.Contains("AUSGABE-GEHEIM-123", done.Raw);                                       // der Agent liest die Zeilen, geschnitten und gekappt
        var rows = await db.ScalarAsync<string>("select string_agg(tool || '|' || coalesce(host, '-') || '|' || result, E'\\n' order by id) from mcp_audit");
        var hostName = (await HostJson(r.Http, r.Cookie, r.Host)).GetProperty("name").GetString()!;
        Assert.Contains($"action_propose|{hostName}|waiting", rows);
        Assert.Contains($"action_propose|{hostName}|unknown_target", rows);
        Assert.Contains("action_state|-|not_found", rows);
        Assert.DoesNotContain("AUSGABE-GEHEIM-123", rows);
        Assert.DoesNotContain("AUSGABE-GEHEIM-123", await db.ScalarAsync<string>("select coalesce(string_agg(coalesce(detail, ''), ' '), '') from security_audit"));
        Assert.DoesNotContain("AUSGABE-GEHEIM-123", await db.ScalarAsync<string>("select coalesce(string_agg(coalesce(result_code, '') || coalesce(reason, ''), ' '), '') from mcp_proposals"));
        Assert.DoesNotContain("AUSGABE-GEHEIM-123", await db.ScalarAsync<string>("select coalesce(string_agg(coalesce(detail, '') || coalesce(target, ''), ' '), '') from host_audit"));
    }
}
