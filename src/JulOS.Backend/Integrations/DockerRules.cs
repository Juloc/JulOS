using System.Text;
using System.Text.Json;
using System.Text.RegularExpressions;

namespace JulOS.Backend.Integrations;

/// <summary>Ein Container, wie ihn die Liste der Docker-API nennt (nur die Felder, die JulOS braucht). Id ist die volle Kennung (64 Hex-Zeichen).</summary>
public sealed record DockerContainer(string Id, string Name, string Image, string State, string Status, string Health, int? ExitCode, long? UptimeSeconds, string Stack, string Service, string Ports, bool LogsLabel, bool ControlLabel);

/// <summary>Reine Regeln zur Docker Engine API (Felder, Zustaende, Formeln), ohne Netz: so lassen sie sich mit Beispielen aus der API-Beschreibung pruefen.</summary>
public static partial class DockerRules
{
    public const int MaxContainers = 200;
    public const string ComposeProject = "com.docker.compose.project", ComposeService = "com.docker.compose.service", LogsLabel = "julos.logs", ControlLabel = "julos.control";

    [GeneratedRegex("^[0-9a-f]{64}$")] public static partial Regex IdPattern { get; }
    [GeneratedRegex(@"\((healthy|unhealthy|health: starting)\)")] private static partial Regex HealthPattern { get; }
    [GeneratedRegex(@"^Exited \((-?\d+)\)")] private static partial Regex ExitPattern { get; }
    [GeneratedRegex(@"^Up (Less than a|About an?|\d+) ?(second|minute|hour|day|week|month|year)s?")] private static partial Regex UpPattern { get; }
    [GeneratedRegex(@"\x1B\[[0-9;?]*[ -/]*[@-~]|\x1B\][^\x07\x1B]*(\x07|\x1B\\)|\x1B[@-Z\\-_]")] private static partial Regex Ansi { get; }

    private static string Clip(string? s, int max) => string.IsNullOrEmpty(s) ? "" : (s.Length <= max ? s : s[..max]);

    /// <summary>Gesundheit aus dem Statustext ("Up 3 hours (healthy)"): healthy, unhealthy, starting oder none. Ein Inspect gibt es nie, der Text der Liste genuegt.</summary>
    public static string Health(string status)
    {
        var m = HealthPattern.Match(status);
        return !m.Success ? "none" : m.Groups[1].Value switch { "healthy" => "healthy", "unhealthy" => "unhealthy", _ => "starting" };
    }

    public static int? ExitCode(string status) => ExitPattern.Match(status) is { Success: true } m && int.TryParse(m.Groups[1].Value, out var c) ? c : null;

    /// <summary>Laufzeit in Sekunden aus "Up 5 seconds", "Up About an hour", "Up 2 days" ... (grob, wie Docker rundet); null, wenn der Text nicht so beginnt.</summary>
    public static long? UptimeSeconds(string status)
    {
        if (UpPattern.Match(status) is not { Success: true } m) return null;
        var word = m.Groups[1].Value;
        if (word.StartsWith("Less", StringComparison.Ordinal)) return 0;
        long n = 1;
        if (!word.StartsWith("About", StringComparison.Ordinal) && !long.TryParse(word, out n)) return null;
        var unit = m.Groups[2].Value switch { "second" => 1L, "minute" => 60L, "hour" => 3600L, "day" => 86400L, "week" => 604800L, "month" => 2592000L, _ => 31536000L };
        return n * unit;
    }

    /// <summary>Veroeffentlichte Ports als "8080→80/tcp", ohne Doppelte (IPv4 und IPv6), ohne die Adressen 0.0.0.0 und ::, hoechstens 8.</summary>
    public static string Ports(JsonElement ports)
    {
        if (ports.ValueKind != JsonValueKind.Array) return "";
        var list = new List<string>();
        foreach (var p in ports.EnumerateArray())
        {
            if (p.ValueKind != JsonValueKind.Object || !p.TryGetProperty("PublicPort", out var pub) || !pub.TryGetInt32(out var pubPort) || !p.TryGetProperty("PrivatePort", out var priv) || !priv.TryGetInt32(out var privPort)) continue;
            var ip = p.TryGetProperty("IP", out var i) && i.ValueKind == JsonValueKind.String ? i.GetString() : null;
            var type = p.TryGetProperty("Type", out var t) && t.ValueKind == JsonValueKind.String ? Clip(t.GetString(), 5) : "tcp";
            var host = ip is null or "" or "0.0.0.0" or "::" ? "" : Clip(ip, 40) + ":";
            var text = $"{host}{pubPort}→{privPort}/{type}";
            if (!list.Contains(text)) list.Add(text);
        }
        return string.Join(", ", list.Take(8));
    }

    /// <summary>Liest GET /containers/json. Etwas, das nicht wie die Liste aussieht, ist <c>invalid</c>; ein einzelner Eintrag ohne gueltige Kennung wird uebersprungen. Hoechstens <see cref="MaxContainers"/>.</summary>
    public static (DockerContainer[] List, bool Truncated) ParseList(byte[] body)
    {
        using var doc = JsonDocument.Parse(body);
        if (doc.RootElement.ValueKind != JsonValueKind.Array) throw new IntegrationException("invalid");
        var list = new List<DockerContainer>();
        var truncated = false;
        foreach (var c in doc.RootElement.EnumerateArray())
        {
            if (c.ValueKind != JsonValueKind.Object) continue;
            var id = Str(c, "Id");
            if (id is null || !IdPattern.IsMatch(id)) continue;
            if (list.Count >= MaxContainers) { truncated = true; break; }
            var name = c.TryGetProperty("Names", out var names) && names.ValueKind == JsonValueKind.Array && names.GetArrayLength() > 0 && names[0].ValueKind == JsonValueKind.String ? names[0].GetString()!.TrimStart('/') : id[..12];
            var status = Clip(Str(c, "Status"), 120);
            var state = (Str(c, "State") ?? "").ToLowerInvariant();
            var labels = c.TryGetProperty("Labels", out var l) && l.ValueKind == JsonValueKind.Object ? l : default;
            string? Label(string k) => labels.ValueKind == JsonValueKind.Object && labels.TryGetProperty(k, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            list.Add(new DockerContainer(id, Clip(name, 128), Clip(Str(c, "Image"), 200), Clip(state, 20), status, Health(status), ExitCode(status), state == "running" ? UptimeSeconds(status) : null,
                Clip(Label(ComposeProject), 64), Clip(Label(ComposeService), 64), c.TryGetProperty("Ports", out var ports) ? Ports(ports) : "", Label(LogsLabel) == "true", Label(ControlLabel) == "true"));
        }
        return ([.. list], truncated);
    }

    private static string? Str(JsonElement o, string name) => o.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>Ampel eines Containers: bad (ungesund, startet dauernd neu, tot), warn (angehalten, mit Fehlercode beendet, Gesundheitspruefung laeuft noch), idle (sauber beendet, erstellt), sonst ok.</summary>
    public static string Light(DockerContainer c) => c.State switch
    {
        "running" => c.Health == "unhealthy" ? "bad" : c.Health == "starting" ? "warn" : "ok",
        "restarting" or "dead" => "bad",
        "paused" => "warn",
        "exited" => c.ExitCode is null or 0 ? "idle" : "warn",
        _ => "idle",
    };

    // ---------- Kennzahlen ----------

    /// <summary>CPU in Prozent eines Kerns mal Kernzahl (wie "docker stats"): (Delta der Container-Zeit / Delta der Systemzeit) x Kerne x 100. Null, wenn kein Delta bekannt ist.</summary>
    public static double? CpuPercent(long total, long system, long prevTotal, long prevSystem, int onlineCpus)
    {
        var cpuDelta = total - prevTotal;
        var sysDelta = system - prevSystem;
        if (cpuDelta < 0 || sysDelta <= 0) return null;
        return Math.Round((double)cpuDelta / sysDelta * Math.Max(onlineCpus, 1) * 100, 2);
    }

    public sealed record StatsSample(long Total, long System, int Cpus, long? PreTotal, long? PreSystem, long? MemUsage, long? MemInactive, long? MemLimit);

    /// <summary>Liest die Antwort von GET /containers/{id}/stats. Der Speicher ohne Datei-Cache: cgroup v2 "inactive_file", v1 "total_inactive_file", sonst "cache".</summary>
    public static StatsSample ParseStats(byte[] body)
    {
        using var doc = JsonDocument.Parse(body);
        var root = doc.RootElement;
        if (root.ValueKind != JsonValueKind.Object) throw new IntegrationException("invalid");
        long? L(JsonElement e, params string[] path)
        {
            foreach (var p in path) { if (e.ValueKind != JsonValueKind.Object || !e.TryGetProperty(p, out e)) return null; }
            return e.ValueKind == JsonValueKind.Number && e.TryGetInt64(out var v) ? v : null;
        }
        var cpu = root.TryGetProperty("cpu_stats", out var c) ? c : default;
        var pre = root.TryGetProperty("precpu_stats", out var pc) ? pc : default;
        var mem = root.TryGetProperty("memory_stats", out var m) ? m : default;
        var cpus = (int?)L(cpu, "online_cpus") ?? (cpu.ValueKind == JsonValueKind.Object && cpu.TryGetProperty("cpu_usage", out var u) && u.TryGetProperty("percpu_usage", out var per) && per.ValueKind == JsonValueKind.Array ? per.GetArrayLength() : 1);
        var inactive = L(mem, "stats", "inactive_file") ?? L(mem, "stats", "total_inactive_file") ?? L(mem, "stats", "cache");
        return new StatsSample(L(cpu, "cpu_usage", "total_usage") ?? 0, L(cpu, "system_cpu_usage") ?? 0, cpus, L(pre, "cpu_usage", "total_usage"), L(pre, "system_cpu_usage"), L(mem, "usage"), inactive, L(mem, "limit"));
    }

    // ---------- Protokolle ----------

    /// <summary>
    /// Der Koerper von GET /containers/{id}/logs. Ohne TTY ist er ein Strom aus Rahmen (8 Byte Kopf: Art 0 bis 2, drei Nullen, Laenge als 32 Bit Big-Endian, dann die Daten); mit TTY ist es reiner Text.
    /// Ohne Inspect laesst sich das nur am Inhalt erkennen (oder am Content-Type, wo die Engine ihn nennt): ein gueltiger Kopf am Anfang heisst Rahmen.
    /// </summary>
    public static string Demux(byte[] body, string? contentType)
    {
        // Nennt die Engine den Typ, gilt er (raw-stream = TTY); sonst entscheidet der Inhalt. Rahmen werden immer auf ihre Form geprueft.
        var multiplexed = contentType is not null && contentType.Contains("raw", StringComparison.OrdinalIgnoreCase) ? false : LooksMultiplexed(body);
        if (!multiplexed) return Encoding.UTF8.GetString(body);
        var sb = new StringBuilder();
        var pos = 0;
        while (pos + 8 <= body.Length && body[pos] <= 2 && body[pos + 1] == 0 && body[pos + 2] == 0 && body[pos + 3] == 0)
        {
            var len = (long)body[pos + 4] << 24 | (long)body[pos + 5] << 16 | (long)body[pos + 6] << 8 | body[pos + 7];
            var take = (int)Math.Min(len, body.Length - pos - 8);
            sb.Append(Encoding.UTF8.GetString(body, pos + 8, take));
            pos += 8 + take;
            if (take < len) break;
        }
        return sb.ToString();
    }

    public static bool LooksMultiplexed(byte[] body) => body.Length >= 8 && body[0] <= 2 && body[1] == 0 && body[2] == 0 && body[3] == 0;

    /// <summary>Macht aus rohem Protokolltext sichere Zeilen: ohne Steuerzeichen und Farbfolgen, hoechstens <paramref name="tail"/> Zeilen und <paramref name="maxBytes"/> Bytes (die neuesten), jede Zeile hoechstens 2000 Zeichen.</summary>
    public static LogTail Lines(string text, int tail, int maxBytes)
    {
        var clean = Ansi.Replace(text.Replace("\r\n", "\n").Replace('\r', '\n'), "");
        var sb = new StringBuilder(clean.Length);
        foreach (var ch in clean) if (ch == '\n' || ch == '\t' || !char.IsControl(ch)) sb.Append(ch);
        var lines = sb.ToString().Split('\n').Select(l => Clip(l, 2000)).ToList();
        while (lines.Count > 0 && lines[^1].Length == 0) lines.RemoveAt(lines.Count - 1);
        var truncated = false;
        if (lines.Count > tail) { lines = lines[^tail..]; truncated = true; }
        var size = 0;
        var keep = new List<string>();
        for (var i = lines.Count - 1; i >= 0; i--)
        {
            size += Encoding.UTF8.GetByteCount(lines[i]) + 1;
            if (size > maxBytes) { truncated = true; break; }
            keep.Add(lines[i]);
        }
        keep.Reverse();
        return new LogTail([.. keep], truncated);
    }
}
