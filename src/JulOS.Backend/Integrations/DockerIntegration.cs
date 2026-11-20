using System.Collections.Concurrent;
using System.Text.Json;
using JulOS.Backend.Modules;

namespace JulOS.Backend.Integrations;

/// <summary>
/// Docker ansehen, ueber einen Socket-Proxy (JULOS_DOCKER_URL, zum Beispiel http://docker-proxy:2375): JulOS spricht nie mit /var/run/docker.sock.
/// <b>Die einzigen Anfragen, die dieser Adapter je baut</b> (die Tests zeichnen jede auf und pruefen das): GET /containers/json?all=true, GET /info, GET /version,
/// GET /containers/{id}/stats?stream=false[&amp;one-shot=true] (nur fuer Ids aus der Liste, hoechstens 12 je Aufruf), GET /containers/{id}/logs?...&amp;tail=N (nur freigegebene Container),
/// und genau eine Pruefanfrage: POST /containers/julos-selftest-none/exec, die der Proxy ablehnen muss (Haertungs-Selbsttest; eines nicht vorhandenen Containers wegen aendert sie nichts, selbst wenn sie durchginge).
/// Kein Inspect (Umgebungsvariablen aller Container waeren zu sehen), kein archive, kein attach, kein anderes POST. Der Browser bekommt nur die benannten Felder, nie Dockers JSON.
/// </summary>
public sealed class DockerIntegration : IIntegration, IStatsSource, ILogSource
{
    public const string SelfTestPath = "/containers/julos-selftest-none/exec";
    private const int LogReadCap = 1024 * 1024, LogKeepBytes = 256 * 1024;

    public string Kind => "docker";
    public string Name => "Docker";
    public string Icon => "box";
    public AddressSource Address => AddressSource.Env;
    public bool UsesCredentials => false;
    public ModuleMode MaxLevel => ModuleMode.Read;      // Steuern (start, stop, restart) kommt in einer spaeteren Runde, siehe docs/INTEGRATIONS.md M5a
    public int DefaultIntervalSeconds => 15;
    public int DefaultMaxBodyKb => 1024;                // die Liste ist gespraechig (Netze, Mounts, Labels): 25 Container sind schnell 100 KB
    public bool SelfTest => true;
    public IReadOnlyList<ActionDef> Actions => [];

    // Merkzettel im Speicher, nie in der Datenbank: beobachtete Neustarts und die letzte CPU-Probe je Container
    private readonly ConcurrentDictionary<Guid, Dictionary<string, Track>> _tracks = new();
    private readonly ConcurrentDictionary<(Guid, string), CpuProbe> _probes = new();
    private sealed class Track { public string State = ""; public long? Uptime; public int Restarts; }
    private sealed record CpuProbe(long Total, long System, DateTimeOffset At);

    public async Task<IntegrationSnapshot> PollAsync(IntegrationContext ctx, CancellationToken ct)
    {
        var listRes = await ctx.GetAsync("/containers/json?all=true", ct, authStatus: false);
        var (containers, truncated) = DockerRules.ParseList(listRes.Body);

        // /info ist Beiwerk (Kernzahl, Speicher, Version): fehlt es (INFO=0 am Proxy), bleibt die Liste und der Zustand ist "degraded"
        var info = new Dictionary<string, string>();
        double? memTotal = null, ncpu = null;
        var partial = false;
        try
        {
            var res = await ctx.GetAsync("/info", ct, authStatus: false);
            using var doc = JsonDocument.Parse(res.Body);
            var r = doc.RootElement;
            if (r.ValueKind != JsonValueKind.Object) throw new IntegrationException("invalid");
            if (r.TryGetProperty("ServerVersion", out var v) && v.ValueKind == JsonValueKind.String) info["version"] = Cut(v.GetString());
            if (r.TryGetProperty("MemTotal", out var m) && m.TryGetInt64(out var mt)) memTotal = mt;
            if (r.TryGetProperty("NCPU", out var n) && n.TryGetInt32(out var nc)) ncpu = nc;
        }
        catch (Exception e) when (e is IntegrationException or JsonException) { partial = true; info["partial"] = "info"; }
        if (truncated) info["truncated"] = DockerRules.MaxContainers.ToString();

        var restarts = Observe(ctx.Id, containers);
        var items = containers
            .OrderBy(c => c.Stack.Length == 0 ? 1 : 0).ThenBy(c => c.Stack, StringComparer.OrdinalIgnoreCase).ThenBy(c => c.Name, StringComparer.OrdinalIgnoreCase)
            .Select(c =>
            {
                var f = new Dictionary<string, string> { ["image"] = c.Image, ["status"] = c.Status, ["health"] = c.Health };
                if (c.Ports.Length > 0) f["ports"] = c.Ports;
                if (c.Service.Length > 0) f["service"] = c.Service;
                if (c.ExitCode is { } code) f["exitCode"] = code.ToString();
                if (restarts.TryGetValue(c.Id, out var rs) && rs > 0) f["restarts"] = rs.ToString();
                if (c.LogsLabel) f["logs"] = "1";
                if (c.ControlLabel) f["control"] = "1";
                return new IntegrationItem(c.Id, "container", c.Name, c.State, DockerRules.Light(c), c.Stack.Length == 0 ? null : c.Stack, f);
            }).ToArray();

        var running = containers.Count(c => c.State == "running");
        var lights = items.Select(i => i.Level).ToArray();
        var light = lights.Contains("bad") ? "bad" : lights.Contains("warn") ? "warn" : running > 0 ? "ok" : "idle";
        var metrics = new List<IntegrationMetric>
        {
            new("running", running, null, "plain"), new("total", containers.Length, null, "plain"),
            new("unhealthy", containers.Count(c => c.State == "running" && c.Health == "unhealthy"), null, "plain"),
            new("restarting", containers.Count(c => c.State == "restarting"), null, "plain"),
            new("crashed", containers.Count(c => c.State == "exited" && c.ExitCode is not (null or 0)), null, "plain"),
        };
        if (ncpu is { } nc2) metrics.Add(new("cpus", nc2, null, "plain"));
        if (memTotal is { } mem) metrics.Add(new("memTotal", mem, null, "bytes"));
        return new IntegrationSnapshot(partial ? "degraded" : "up", light, [.. metrics], items, ctx.Time.GetUtcNow(), listRes.Ms, info);
    }

    private static string Cut(string? s) => string.IsNullOrEmpty(s) ? "" : s.Length <= 40 ? s : s[..40];

    /// <summary>Zaehlt Neustarts, die JulOS beobachtet hat (die Liste hat keinen RestartCount, der steht nur im Inspect): der Zustand "restarting" kommt neu, oder die Laufzeit wird kleiner.</summary>
    private Dictionary<string, int> Observe(Guid id, DockerContainer[] list)
    {
        var tracks = _tracks.GetOrAdd(id, _ => []);
        lock (tracks)
        {
            foreach (var gone in tracks.Keys.Except(list.Select(c => c.Id)).ToArray()) tracks.Remove(gone);
            foreach (var c in list)
            {
                if (!tracks.TryGetValue(c.Id, out var t)) { tracks[c.Id] = new Track { State = c.State, Uptime = c.UptimeSeconds }; continue; }
                if (c.State == "restarting" && t.State != "restarting") t.Restarts++;
                else if (c.UptimeSeconds is { } now && t.Uptime is { } before && now < before) t.Restarts++;
                t.State = c.State; t.Uptime = c.UptimeSeconds;
            }
            return tracks.ToDictionary(k => k.Key, k => k.Value.Restarts);
        }
    }

    // ---------- Test-Verbindung und Haertungs-Selbsttest ----------

    public async Task<IntegrationTest> TestAsync(IntegrationContext ctx, CancellationToken ct)
    {
        var checks = new List<IntegrationCheck>();
        var info = new Dictionary<string, string>();
        string? fatal = null;

        async Task<bool> Step(string name, Func<Task> run, bool required = true)
        {
            try { await run(); checks.Add(new IntegrationCheck(name, true, null)); return true; }
            catch (Exception e) when (e is IntegrationException or JsonException)
            {
                var code = e is IntegrationException ie ? ie.Code : "invalid";
                checks.Add(new IntegrationCheck(name, false, code));
                if (required) fatal ??= code;
                return false;
            }
        }

        await Step("version", async () =>
        {
            var res = await ctx.GetAsync("/version", ct, authStatus: false);
            using var doc = JsonDocument.Parse(res.Body);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) throw new IntegrationException("invalid");
            foreach (var (key, name) in new[] { ("version", "Version"), ("apiVersion", "ApiVersion"), ("os", "Os"), ("arch", "Arch") })
                if (doc.RootElement.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String) info[key] = Cut(v.GetString());
        });
        await Step("containers", async () =>
        {
            var res = await ctx.GetAsync("/containers/json?all=true", ct, authStatus: false);
            info["containers"] = DockerRules.ParseList(res.Body).List.Length.ToString();
        });
        await Step("info", async () => { var res = await ctx.GetAsync("/info", ct, authStatus: false); using var _ = JsonDocument.Parse(res.Body); }, required: false);

        // Haertung: der Proxy muss ein POST ablehnen (403, oder 405). Antwortet stattdessen Docker selbst (404 fuer den nicht vorhandenen Container), ist der Proxy nicht dicht.
        if (fatal is null)
        {
            try
            {
                var res = await ctx.SendAsync(HttpMethod.Post, SelfTestPath, ct, maxBytes: 4096);
                var refused = res.Status is 403 or 405;
                checks.Add(new IntegrationCheck("hardened", refused, refused ? null : "notHardened"));
                if (!refused) fatal = "notHardened";
            }
            catch (IntegrationException e) { checks.Add(new IntegrationCheck("hardened", false, e.Code)); fatal = e.Code; }
        }
        return new IntegrationTest(fatal is null, fatal, [.. checks], info);
    }

    // ---------- Kennzahlen je Container ----------

    public async Task<ItemStats[]> StatsAsync(IntegrationContext ctx, IReadOnlyList<IntegrationItem> items, CancellationToken ct)
    {
        var tasks = items.Where(i => DockerRules.IdPattern.IsMatch(i.Id)).Select(async i =>
        {
            var now = ctx.Time.GetUtcNow();
            var prev = _probes.TryGetValue((ctx.Id, i.Id), out var p) && now - p.At < TimeSpan.FromMinutes(3) && now > p.At ? p : null;
            // Mit eigener Vorprobe genuegt ein Schnappschuss (one-shot, schnell); ohne sie rechnet der Daemon selbst gegen eine Probe eine Sekunde davor
            var path = $"/containers/{i.Id}/stats?stream=false" + (prev is null ? "" : "&one-shot=true");
            try
            {
                var res = await ctx.GetAsync(path, ct, authStatus: false);
                var s = DockerRules.ParseStats(res.Body);
                double? cpu = prev is not null ? DockerRules.CpuPercent(s.Total, s.System, prev.Total, prev.System, s.Cpus)
                    : s.PreTotal is > 0 && s.PreSystem is > 0 ? DockerRules.CpuPercent(s.Total, s.System, s.PreTotal.Value, s.PreSystem.Value, s.Cpus) : null;
                if (s.System > 0) _probes[(ctx.Id, i.Id)] = new CpuProbe(s.Total, s.System, now);
                long? used = s.MemUsage is { } u ? Math.Max(0, u - (s.MemInactive ?? 0)) : null;
                double? pct = used is { } uu && s.MemLimit is > 0 ? Math.Round((double)uu / s.MemLimit.Value * 100, 1) : null;
                return new ItemStats(i.Id, cpu, used, s.MemLimit, pct);
            }
            catch (Exception e) when (e is IntegrationException or JsonException) { return new ItemStats(i.Id, null, null, null, null); }
        });
        return await Task.WhenAll(tasks);
    }

    // ---------- Protokolle ----------

    public bool CanLogs(IntegrationItem item, IntegrationSettings s) => s.DockerLogsForAll || item.Fields.GetValueOrDefault("logs") == "1";

    public async Task<LogTail> LogsAsync(IntegrationContext ctx, IntegrationItem item, int tail, CancellationToken ct)
    {
        if (!DockerRules.IdPattern.IsMatch(item.Id)) throw new IntegrationException("invalid");
        var res = await ctx.GetAsync($"/containers/{item.Id}/logs?stdout=1&stderr=1&tail={tail}&timestamps=1", ct, maxBytes: LogReadCap, authStatus: false);
        return DockerRules.Lines(DockerRules.Demux(res.Body, res.ContentType), tail, LogKeepBytes);
    }
}
