using System.Collections.Concurrent;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Backend.Services;
using JulOS.Frontend.Hosts;

namespace JulOS.Frontend.Mcp;

/// <summary>
/// Stufe 2 des Zugangs fuer KI-Agenten (docs/MCP-PHASE2.md): ein Agent schlaegt eine vorhandene Host-Aktion vor, der Besitzer erlaubt oder lehnt ab, erst dann laeuft sie, genau wie von ihm gestartet.
/// Hier stehen die drei Werkzeuge (action_propose, action_state, logs_read) und die Seite des Besitzers (freigeben, ablehnen, Stand nachtragen). Es gibt kein Werkzeug, das freigibt oder ausfuehrt:
/// der Agent kommt nur bis "Vorschlag gespeichert". Die Ausfuehrung geht ueber denselben <see cref="HostActionService"/> wie die Host-Seite (alle Pruefungen, Bestaetigung, Verlauf), mit der Sitzung des Besitzers.
/// </summary>
internal sealed class McpProposals(HostStore hosts, McpProposalStore store, HostActionService actions, PushStore pushStore, PushService pusher, McpClientStore clients, TimeProvider time, ILogger<McpProposals> log)
{
    /// <summary>Art des Eintrags in der Liste der Meldungen (alert_log.kind).</summary>
    public const string LogKind = "mcp.proposal";

    private const int TailLines = 20, FreeLogsPolls = 120, MaxLogChars = 40_000;
    private readonly ConcurrentDictionary<Guid, byte> _deciding = new();       // Vorschlaege, die gerade freigegeben werden: ein doppelter Tipp laeuft nicht doppelt

    private static McpOutcome Denied(ActionDenied d, string? host = null)
    {
        // "Aktionen fuer diesen Host aus" heisst fuer den Agenten schlicht "nicht erlaubt"
        var code = d.Code == "control_off" ? "not_permitted" : d.Code;
        return McpTools.Fail(code, code == "not_permitted" ? "Actions are not allowed for this host." : null, host);
    }

    private static string? Str(JsonElement args, string name) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    private static bool WrongType(JsonElement args, string name, JsonValueKind kind) =>
        args.ValueKind == JsonValueKind.Object && args.TryGetProperty(name, out var v) && v.ValueKind != kind && v.ValueKind != JsonValueKind.Null;

    private static int? Lines(JsonElement args) => args.ValueKind == JsonValueKind.Object && args.TryGetProperty("lines", out var l) && l.ValueKind == JsonValueKind.Number && l.TryGetInt32(out var n) ? Math.Clamp(n, 10, 200) : null;

    // ---------------------------------------------------------------- Werkzeuge

    public async Task<McpOutcome> CallAsync(McpClient client, string tool, JsonElement args, CancellationToken ct)
    {
        if (!client.CanProposeAnywhere) return McpTools.Fail("not_permitted", "This access may only read.");
        if (tool == "action_state") return await StateAsync(client, args, ct);

        foreach (var name in new[] { "host", "action", "target", "reason" })
            if (WrongType(args, name, JsonValueKind.String)) return McpTools.Fail("bad_args", name + " must be a string.");
        if (WrongType(args, "lines", JsonValueKind.Number)) return McpTools.Fail("bad_args", "lines must be a number.");

        var mine = (await hosts.ListAsync(client.UserId, ct)).Where(h => client.CanPropose(h.Id)).ToList();
        var wanted = Str(args, "host");
        if (wanted is null) return McpTools.Fail("bad_args", "host is required (name or id from hosts_list).");
        var (found, ambiguous) = McpRules.ResolveHost(wanted, mine.Select(x => (x.Id, x.Name)));
        if (ambiguous) return McpTools.Fail("bad_args", "More than one host has this name: use the id from hosts_list.");
        if (found is null) return McpTools.Fail("host_not_found", "No such host.");          // auch ein Host, den der Zugang nur lesen darf
        var host = mine.First(x => x.Id == found);
        var target = string.IsNullOrWhiteSpace(Str(args, "target")) ? null : Str(args, "target")!.Trim();

        if (tool == "action_propose")
        {
            var action = Str(args, "action");
            if (HostActions.Find(action) is null) return McpTools.Fail("unknown_action", "No such action.", host.Name);
            return await ProposeAsync(client, host, action!, target, Lines(args), McpRules.CleanReason(Str(args, "reason")), ct);
        }
        return await LogsAsync(client, host, target, Lines(args), ct);
    }

    private async Task<McpOutcome> ProposeAsync(McpClient client, HostRecord host, string action, string? target, int? lines, string? reason, CancellationToken ct)
    {
        // Dieselben Pruefungen wie der Besitzer beim Vorbereiten (Pause, Stufe, Verbindung, Ziel in der Liste des Agenten); die Bestaetigung selbst wird nicht ausgestellt
        var (conf, denied) = await actions.PreviewAsync(client.UserId, host.Id, action, target, true, ct);
        if (conf is null) return Denied(denied!, host.Name);
        var id = await store.AddAsync(client.UserId, client.Id, client.Name, host.Id, host.Name, conf.Action, conf.Target, conf.TargetName, action.StartsWith("logs.", StringComparison.Ordinal) ? lines ?? 100 : null, reason, ct);
        if (id is not { } pid) return McpTools.Fail("too_many_proposals", "Too many proposals are waiting for the owner. Wait until he decided some.", host.Name);
        await NotifyAsync(client, host, conf, reason, pid, ct);
        var p = (await store.GetAsync(client.UserId, pid, ct))!;
        return McpTools.Ok("waiting", host.Name, JsonSerializer.Serialize(new McpProposedAnswer(pid.ToString(), p.State, p.ExpiresAt), McpJson.Default.McpProposedAnswer));
    }

    /// <summary>Push-Nachricht und Eintrag in der Liste der Meldungen. Ruhezeiten gelten hier nicht: auf einen Vorschlag wartet der Besitzer. Scheitert das Senden, bleibt der Vorschlag trotzdem gespeichert (er steht in den Einstellungen).</summary>
    private async Task NotifyAsync(McpClient client, HostRecord host, ActionConfirmation conf, string? reason, Guid id, CancellationToken ct)
    {
        try
        {
            var payload = PushPayload.Build([new PushItem(host.Name, "proposal", "alert", host.Id, conf.Action, client.Name, conf.TargetName ?? conf.Target, reason, id)]);
            var outcome = await pusher.SendAsync(client.UserId, payload, CancellationToken.None);
            await pushStore.AddLogAsync(client.UserId, time.GetUtcNow(), host.Id, host.Name, "proposal", LogKind, id.ToString(), outcome.Sent > 0 ? "sent" : outcome.Devices == 0 ? "none" : "dropped", ct);
        }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("MCP: Push fuer Vorschlag nicht gesendet ({Type})", e.GetType().Name); }
    }

    private async Task<McpOutcome> LogsAsync(McpClient client, HostRecord host, string? target, int? lines, CancellationToken ct)
    {
        if (target is null) return McpTools.Fail("bad_args", "target is required (service unit or container id).", host.Name);
        var action = HostActions.ValidTarget(HostActions.Find("logs.unit")!, target) ? "logs.unit" : HostActions.ValidTarget(HostActions.Find("logs.container")!, target) ? "logs.container" : null;
        if (action is null) return McpTools.Fail("invalid_target", "target is neither a service unit nor a container id.", host.Name);
        var n = lines ?? 100;
        if (!client.CanReadLogsFree(host.Id)) return await ProposeAsync(client, host, action, target, n, null, ct);

        // Freie Logs: der Besitzer hat sie fuer diesen Host erlaubt; sie laufen sofort ueber den Aktionsdienst, als haette er sie selbst geoeffnet
        var who = HostActionService.OwnerIdentity(client.UserId);
        var (conf, denied) = await actions.PrepareAsync(who, host.Id, action, target, n, ct);
        if (conf is null) return Denied(denied!, host.Name);
        var (job, denied2) = await actions.RunAsync(who, host.Id, conf.Token, action, conf.Target, null, true, false, ct, "mcp:" + client.Name);
        if (job is null) return Denied(denied2!, host.Name);
        HostActionJob? j = job;
        for (var i = 0; i < FreeLogsPolls && j is { Final: false }; i++)
        {
            await Task.Delay(250, ct);
            j = await actions.GetJobAsync(client.UserId, host.Id, job.Id, ct);
        }
        if (j is not { Final: true }) return McpTools.Fail("timeout", "The agent did not answer in time.", host.Name);
        if (j.State == "failed") return McpTools.Fail(j.Error ?? "failed", null, host.Name);
        var all = j.Result?.Lines ?? [.. (j.Result?.Output ?? "").Split('\n')];
        var text = new List<string>(all.TakeLast(n));
        while (text.Sum(x => x.Length + 1) > MaxLogChars && text.Count > 0) text.RemoveAt(0);          // die aeltesten Zeilen fallen zuerst weg
        return McpTools.Ok("ok", host.Name, JsonSerializer.Serialize(new McpLogsAnswer(host.Name, conf.TargetName ?? target, [.. text]), McpJson.Default.McpLogsAnswer));
    }

    private async Task<McpOutcome> StateAsync(McpClient client, JsonElement args, CancellationToken ct)
    {
        if (!Guid.TryParse(Str(args, "proposal"), out var id)) return McpTools.Fail("bad_args", "proposal must be an id from action_propose.");
        if (await store.GetForClientAsync(client.Id, id, ct) is not { } found) return McpTools.Fail("not_found", "No such proposal.");       // auch der Vorschlag eines anderen Zugangs
        var p = await SyncAsync(found, ct);
        McpJobAnswer? job = null;
        if (p.Job is not null && await actions.GetJobAsync(p.UserId, p.HostId, p.Job, ct) is { } j)
        {
            lock (j)
            {
                var tail = j.Tail.Count > 0 ? [.. j.Tail] : j.Result?.Log ?? j.Result?.Lines ?? [.. (j.Result?.Output ?? "").Split('\n', StringSplitOptions.RemoveEmptyEntries)];
                job = new McpJobAnswer(j.State, j.Done, j.Total, [.. tail.TakeLast(TailLines).Select(l => l.Length <= 300 ? l : l[..300])], j.Error, j.Result?.RebootRequired == true);
            }
        }
        return McpTools.Ok("ok", p.HostName, JsonSerializer.Serialize(new McpProposalStateAnswer(p.Id.ToString(), p.Action, p.HostName, p.TargetName ?? p.Target, p.State, p.CreatedAt, p.DecidedAt, p.ResultCode, job), McpJson.Default.McpProposalStateAnswer));
    }

    // ---------------------------------------------------------------- Seite des Besitzers

    /// <summary>
    /// Traegt das Ende eines laufenden Auftrags nach: ok oder failed (mit dem Code der Aktion). Der Auftrag lebt im Speicher des Aktionsdienstes; ist er weg (Neustart des Servers), wird der
    /// Vorschlag "failed" mit "job_unknown". Gewaehlt statt eines Hakens im Aktionsdienst: kein Eingriff dort, und lesen, Anzeigen und der Minutentakt tragen es zuverlaessig nach.
    /// </summary>
    public async Task<McpProposal> SyncAsync(McpProposal p, CancellationToken ct)
    {
        if (p.State != "running" || p.Job is null) return p;
        var job = await actions.GetJobAsync(p.UserId, p.HostId, p.Job, ct);
        string? to = null, code = null;
        if (job is null) { to = "failed"; code = "job_unknown"; }
        else if (job.Final) lock (job) { to = job.State == "failed" ? "failed" : "ok"; code = job.Error ?? "ok"; }
        if (to is null) return p;
        await store.MoveAsync(p.Id, "running", to, null, code, ct);
        return await store.GetAsync(p.UserId, p.Id, ct) ?? p;
    }

    /// <summary>Der Minutentakt: abgelaufene Vorschlaege markieren, laufende nachtragen.</summary>
    public async Task TickAsync(CancellationToken ct)
    {
        await store.ExpireAsync(ct);
        foreach (var p in await store.RunningAsync(ct)) await SyncAsync(p, ct);
    }

    /// <summary>
    /// Der Besitzer erlaubt: pruefen, ob der Vorschlag noch gilt, dann Bestaetigung ausstellen und ausfuehren, beides mit seiner Sitzung und seinem Haekchen oder getippten Namen (der Dienst verlangt sie wie bei jeder Aktion).
    /// Fehlt das Haekchen oder stimmt der Name nicht, bleibt der Vorschlag wartend und der Besitzer kann noch einmal tippen. Jedes andere Nein des Dienstes macht ihn "failed" mit dessen Code.
    /// </summary>
    public async Task<(McpProposal? Proposal, ActionDenied? Denied)> ApproveAsync(SessionIdentity who, Guid id, bool acknowledged, string? typed, bool full, CancellationToken ct)
    {
        if (await store.GetAsync(who.UserId, id, ct) is not { } p) return (null, new(404, "proposal_not_found"));
        if (!_deciding.TryAdd(id, 0)) return (null, new(409, "busy"));
        try
        {
            if (p.State != "waiting") return (null, new(409, "not_waiting"));
            if (p.ExpiresAt <= time.GetUtcNow()) { await store.MoveAsync(id, "waiting", "expired", ct: ct); return (null, new(409, "expired")); }
            // Der Zugang darf nicht inzwischen gesperrt, geloescht oder herabgestuft sein: sein Vorschlag gilt dann nicht mehr
            if (p.ClientId is not { } cid || await clients.GetAsync(cid, ct) is not { Active: true } c || c.IsExpired(time.GetUtcNow()) || !c.CanPropose(p.HostId))
            { await store.MoveAsync(id, "waiting", "cancelled", resultCode: "client_withdrawn", ct: ct); return (null, new(409, "client_withdrawn")); }

            // Erst die Stufe lesen: fehlt das Haekchen oder der Name, bleibt alles wie es ist (und es bleibt keine ungenutzte Bestaetigung liegen)
            var (conf, denied) = await actions.PreviewAsync(who.UserId, p.HostId, p.Action, p.Target, false, ct);
            if (conf is null) return await Fail(p, denied!, ct);
            if (conf.Confirm.Demand == ConfirmDemand.Check && !acknowledged || conf.TypeToConfirm is not null && string.IsNullOrWhiteSpace(typed)) return (null, new(400, "confirm_required"));
            if (conf.TypeToConfirm is not null && !string.Equals(typed!.Trim(), conf.TypeToConfirm, StringComparison.OrdinalIgnoreCase)) return (null, new(400, "typed_mismatch"));

            var (prepared, d1) = await actions.PrepareAsync(who, p.HostId, p.Action, p.Target, p.Lines, ct);
            if (prepared is null) return await Fail(p, d1!, ct);
            var (job, d2) = await actions.RunAsync(who, p.HostId, prepared.Token, p.Action, p.Target, typed, acknowledged, full, ct, "mcp:" + p.ClientName);
            if (job is null) return d2!.Code is "confirm_required" or "typed_mismatch" ? (null, d2) : await Fail(p, d2, ct);
            await store.DecideWaitingAsync(id, "running", job.Id, null, ct);
            return (await store.GetAsync(who.UserId, id, ct), null);
        }
        finally { _deciding.TryRemove(id, out _); }
    }

    private async Task<(McpProposal?, ActionDenied?)> Fail(McpProposal p, ActionDenied d, CancellationToken ct)
    {
        await store.DecideWaitingAsync(p.Id, "failed", null, d.Code, ct);
        return (null, d);
    }

    public async Task<(McpProposal? Proposal, ActionDenied? Denied)> DenyAsync(Guid userId, Guid id, CancellationToken ct)
    {
        if (await store.GetAsync(userId, id, ct) is not { } p) return (null, new(404, "proposal_not_found"));
        if (!await store.DecideWaitingAsync(id, "denied", null, "denied", ct)) return (null, new(409, "not_waiting"));
        return (await store.GetAsync(userId, id, ct), null);
    }
}
