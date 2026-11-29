using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Frontend.Hosts;
using JulOS.Integrations.Agent;

namespace JulOS.Frontend.Mcp;

/// <summary>ReadOnly: aendert das Werkzeug nichts (Lese-Werkzeuge); terminal_send tippt und ist darum nicht nur lesend.</summary>
internal sealed record McpToolDef(string Name, string Title, string Description, string SchemaJson, bool ReadOnly = true);

/// <summary>Code: kurzer Ergebniscode fuer den Verlauf (ok, host_not_found, offline, ...). Host: der Name des aufgeloesten Hosts, wenn es einen gab (nie der Text aus dem Aufruf). Text: die Antwort als JSON, schon gereinigt.
/// Audited: der Eintrag im Verlauf ist schon geschrieben (terminal_send schreibt ihn vor dem Tippen: ohne Eintrag keine Eingabe).</summary>
internal sealed record McpOutcome(string Code, string? Host, string Text, bool IsError, bool Audited = false);

/// <summary>
/// Die sieben Lese-Werkzeuge (docs/MCP.md, Stufe 1). Jedes liefert dieselben Daten wie die Host-Seite und geht denselben Weg: HostInfoService (dasselbe Zwischenspeicher, dieselben Parser, dieselben Grenzen),
/// der Verlauf des Hosts, die Liste der Meldungen. Nur Hosts, die der Zugang mit Stufe "read" sehen darf; jeder andere Host ist "nicht gefunden", ob es ihn gibt oder nicht. Es gibt kein Werkzeug,
/// das etwas ausfuehrt, freigibt oder Einstellungen aendert (der Test sucht danach). Alles, was ein Werkzeug zurueckgibt, geht durch <see cref="McpRedact"/> und ist in der Laenge begrenzt.
/// </summary>
internal sealed class McpTools(HostStore hosts, AgentStore agents, AgentLinks links, HostInfoService info, HostActionService actions, PushStore push)
{
    private const string HostOnly = """{"type":"object","properties":{"host":{"type":"string","description":"Name or id of a host from hosts_list"}},"required":["host"],"additionalProperties":false}""";

    public static readonly McpToolDef[] Defs =
    [
        new("hosts_list", "List hosts", "The hosts this access may see: id, name, whether the agent is connected, system, agent version and what the agent can report. Start here.",
            """{"type":"object","properties":{},"additionalProperties":false}"""),
        new("host_status", "Host status", "System values of a host: load, memory, disks, network, restart needed, health of disks and RAID. Same data as the host page.", HostOnly),
        new("host_updates", "Host updates", "Pending updates of a host and how many are security updates, plus how old the package lists are.", HostOnly),
        new("host_services", "Host services", "Failed services (systemd units) of a host.", HostOnly),
        new("host_docker", "Host Docker containers", "Docker containers of a host with image, state and Compose project.", HostOnly),
        new("host_history", "Host action history", "The last entries of the action history of a host (who did what, as short codes; never output or log lines).",
            """{"type":"object","properties":{"host":{"type":"string","description":"Name or id of a host from hosts_list"},"limit":{"type":"integer","minimum":1,"maximum":50,"description":"How many entries, newest first (default 20)"}},"required":["host"],"additionalProperties":false}"""),
        new("alerts_recent", "Recent alerts", "The last alert messages (push messages) for the hosts this access may see, newest first.",
            """{"type":"object","properties":{"host":{"type":"string","description":"Only this host (name or id)"},"limit":{"type":"integer","minimum":1,"maximum":50,"description":"How many entries (default 20)"}},"additionalProperties":false}"""),
    ];

    public static bool Known(string? name) => Defs.Any(d => d.Name == name);

    private static McpOutcome Fail(string code, string? message = null, string? host = null) =>
        new(code, host, JsonSerializer.Serialize(new McpToolError(code, message), McpJson.Default.McpToolError), true);

    /// <summary>Reinigt und begrenzt die Antwort; was zu lang waere, wird nicht abgeschnitten (kaputtes JSON), sondern gemeldet.</summary>
    private static McpOutcome Ok(string code, string? host, string json)
    {
        using var doc = JsonDocument.Parse(json);
        var clean = McpRedact.Json(doc.RootElement);
        return clean.Length > McpRules.MaxAnswerChars ? Fail("too_large", "The answer is longer than allowed.", host) : new McpOutcome(code, host, clean, false);
    }

    private static string StateCode<T>(HostInfoResult<T> r) where T : class => r.State == "ok" ? "ok" : r.Error is { } e ? r.State + ":" + e : r.State;

    private static int Limit(JsonElement args) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty("limit", out var l) && l.ValueKind == JsonValueKind.Number && l.TryGetInt32(out var n) ? Math.Clamp(n, 1, McpRules.MaxListItems) : McpRules.DefaultListItems;

    public async Task<McpOutcome> CallAsync(McpClient client, string tool, JsonElement args, CancellationToken ct)
    {
        if (args.ValueKind is not (JsonValueKind.Object or JsonValueKind.Undefined or JsonValueKind.Null)) return Fail("bad_args", "arguments must be an object.");
        var mine = (await hosts.ListAsync(client.UserId, ct)).Where(h => client.CanRead(h.Id)).ToList();

        if (tool == "hosts_list") return await HostsAsync(client, mine, ct);

        // host: Name oder Kennung; fehlt er bei alerts_recent, gelten alle Hosts des Zugangs
        string? wanted = null;
        if (args.ValueKind == JsonValueKind.Object && args.TryGetProperty("host", out var h))
        {
            if (h.ValueKind != JsonValueKind.String) return Fail("bad_args", "host must be a string.");
            wanted = h.GetString();
        }
        Guid? hostId = null;
        if (wanted is not null || tool != "alerts_recent")
        {
            if (wanted is null) return Fail("bad_args", "host is required (name or id from hosts_list).");
            var (found, ambiguous) = McpRules.ResolveHost(wanted, mine.Select(x => (x.Id, x.Name)));
            if (ambiguous) return Fail("bad_args", "More than one host has this name: use the id from hosts_list.");
            if (found is null) return Fail("host_not_found", "No such host.");     // gleiche Antwort fuer einen Host, den es nicht gibt, und einen, den dieser Zugang nicht sehen darf
            hostId = found;
        }
        var hostName = hostId is { } hid ? mine.First(x => x.Id == hid).Name : null;

        switch (tool)
        {
            case "host_status":
                { var r = await info.GetAsync(client.UserId, hostId!.Value, HostInfoEndpoints.Status, false, ct); return r is null ? Fail("host_not_found", "No such host.") : Ok(StateCode(r), hostName, JsonSerializer.Serialize(new HostStatusResponse(r.State, r.At, r.Stale, r.Error, r.Data), AppJson.Default.HostStatusResponse)); }
            case "host_updates":
                {
                    var r = await info.GetAsync(client.UserId, hostId!.Value, HostInfoEndpoints.Updates, false, ct);
                    if (r is null) return Fail("host_not_found", "No such host.");
                    // die Liste der Pakete kuerzer als auf der Seite: die Zahlen (Count, Security) bleiben vollstaendig
                    var data = r.Data is { } d && d.Packages.Length > McpRules.MaxPackages ? d with { Packages = d.Packages[..McpRules.MaxPackages], Truncated = true } : r.Data;
                    return Ok(StateCode(r), hostName, JsonSerializer.Serialize(new HostUpdatesResponse(r.State, r.At, r.Stale, r.Error, data), AppJson.Default.HostUpdatesResponse));
                }
            case "host_services":
                { var r = await info.GetAsync(client.UserId, hostId!.Value, HostInfoEndpoints.Services, false, ct); return r is null ? Fail("host_not_found", "No such host.") : Ok(StateCode(r), hostName, JsonSerializer.Serialize(new HostServicesResponse(r.State, r.At, r.Stale, r.Error, r.Data), AppJson.Default.HostServicesResponse)); }
            case "host_docker":
                { var r = await info.GetAsync(client.UserId, hostId!.Value, HostInfoEndpoints.Docker, false, ct); return r is null ? Fail("host_not_found", "No such host.") : Ok(StateCode(r), hostName, JsonSerializer.Serialize(new HostDockerResponse(r.State, r.At, r.Stale, r.Error, r.Data), AppJson.Default.HostDockerResponse)); }
            case "host_history":
                {
                    var list = await actions.HistoryAsync(client.UserId, hostId!.Value, Limit(args), ct);
                    if (list is null) return Fail("host_not_found", "No such host.");
                    return Ok("ok", hostName, JsonSerializer.Serialize(new McpHistoryAnswer(hostName!, [.. list.Select(e => new McpHistoryEntry(e.At, e.UserName, e.Action, e.Target, e.Event, e.Detail))]), McpJson.Default.McpHistoryAnswer));
                }
            case "alerts_recent":
                {
                    var names = mine.ToDictionary(x => x.Id, x => x.Name);
                    var log = await push.LogAsync(client.UserId, null, PushStore.KeepLog, ct);
                    var rows = log.Where(a => a.HostId is { } id && names.ContainsKey(id) && (hostId is null || id == hostId)).Take(Limit(args));
                    return Ok("ok", hostName, JsonSerializer.Serialize(new McpAlertsAnswer([.. rows.Select(a => new McpAlertEntry(a.At, names[a.HostId!.Value], a.Rule, a.Kind, a.Detail))]), McpJson.Default.McpAlertsAnswer));
                }
            default: return Fail("unknown_tool");
        }
    }

    private async Task<McpOutcome> HostsAsync(McpClient client, List<HostRecord> mine, CancellationToken ct)
    {
        var agentOf = (await agents.ListAsync(client.UserId, ct)).ToDictionary(a => a.HostId);
        var entries = new List<McpHostEntry>();
        foreach (var h in mine)
        {
            var agent = agentOf.GetValueOrDefault(h.Id);
            var live = links.Get(h.Id, client.UserId) is not null ? links.Status(h.Id) : null;
            var state = agent is null ? "no_agent" : live is not null ? "online" : "offline";
            entries.Add(new McpHostEntry(h.Id, h.Name, state, live is not null, live?.Hostname ?? agent?.Hostname, live?.Os ?? agent?.Os, live?.Version ?? agent?.Version, live?.Platform ?? agent?.Platform, [.. live?.Caps ?? []]));
        }
        return Ok("ok", null, JsonSerializer.Serialize(new McpHostsAnswer([.. entries]), McpJson.Default.McpHostsAnswer));
    }
}
