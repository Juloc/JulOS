using System.Collections.Concurrent;

using JulOS.Integrations.Agent;

namespace JulOS.Frontend.Hosts;

/// <summary>Ein Punkt der Kurve eines Hosts: CPU-Last in Prozent der Kerne, RAM und Hauptplatte in Prozent, die hoechste Temperatur (null, wenn unbekannt).</summary>
internal sealed record HostTrendPoint(DateTimeOffset At, int? Cpu, int? Ram, int? Disk, int? Temp);

/// <summary>
/// Der kurze Verlauf je Host fuer die Hosts-Uebersicht (docs/SHELL-UMBAU.md Punkt 15): hoechstens <see cref="Capacity"/> Punkte (24 Stunden bei einem Punkt alle 5 Minuten),
/// nur im Speicher; nach einem Neustart beginnt er leer. Geschrieben vom <see cref="HostSampler"/>.
/// </summary>
internal sealed class HostTrend
{
    public const int Capacity = 288;
    private readonly ConcurrentDictionary<Guid, Queue<HostTrendPoint>> _points = new();

    public void Add(Guid hostId, HostTrendPoint p)
    {
        var q = _points.GetOrAdd(hostId, _ => new Queue<HostTrendPoint>());
        lock (q) { q.Enqueue(p); while (q.Count > Capacity) q.Dequeue(); }
    }

    /// <summary>Die Punkte seit <paramref name="since"/> (aelteste zuerst)</summary>
    public HostTrendPoint[] Get(Guid hostId, DateTimeOffset since)
    {
        if (!_points.TryGetValue(hostId, out var q)) return [];
        lock (q) return [.. q.Where(p => p.At >= since)];
    }

    public void Forget(Guid hostId) => _points.TryRemove(hostId, out _);

    /// <summary>Der Punkt aus den Systemwerten: Last der letzten Minute je Kern (hoechstens 400 %), belegter RAM ohne Zwischenspeicher, die Hauptplatte ("/", sonst die vollste), die heisseste Temperatur</summary>
    public static HostTrendPoint Point(HostSysinfo s, DateTimeOffset at)
    {
        int? cpu = s.Load is { Length: > 0 } l && s.CpuCount > 0 ? (int)Math.Round(Math.Min(400, l[0] / s.CpuCount * 100)) : null;
        int? ram = s.Memory.TotalBytes > 0 ? (int)Math.Round((s.Memory.TotalBytes - s.Memory.AvailableBytes) * 100.0 / s.Memory.TotalBytes) : null;
        var disk = s.Disks.FirstOrDefault(d => d.Mount == "/") ?? s.Disks.OrderByDescending(d => d.Percent).FirstOrDefault();
        int? temp = s.Temps is { Length: > 0 } t ? t.Max(x => x.C) : null;
        return new HostTrendPoint(at, cpu, ram, disk is null ? null : (int)Math.Round(disk.Percent), temp);
    }
}

/// <summary>
/// Fragt alle 5 Minuten jeden verbundenen Host-Agenten mit sysinfo einmal nach seinen Systemwerten und legt einen Punkt in den Verlauf (docs/SHELL-UMBAU.md Punkt 15, docs/HOST-AGENT.md).
/// Das ist die eine Ausnahme von "der Server fragt nur, wenn jemand hinsieht": eine kleine, lesende Anfrage je Host, ueber denselben Zwischenspeicher wie die Seiten (sieht gerade
/// jemand hin, kostet sie nichts). Nicht verbundene Hosts fallen aus; nach Fehlern wartet ein Host 1, 2, 4 ... bis 12 Runden (eine Stunde).
/// </summary>
internal sealed class HostSampler(AgentLinks links, HostInfoService info, HostTrend trend, TimeProvider time, ILogger<HostSampler> log) : BackgroundService
{
    public static readonly TimeSpan Every = TimeSpan.FromMinutes(5);
    private readonly Dictionary<Guid, (int Failures, int SkipUntilRound)> _backoff = new();
    private int _round;

    /// <summary>Eine Runde: gibt die Zahl der gefragten Hosts zurueck (fuer Tests)</summary>
    public async Task<int> RunOnceAsync(CancellationToken ct)
    {
        _round++;
        var asked = 0;
        foreach (var (hostId, userId, caps) in links.Connected())
        {
            if (!caps.Contains("sysinfo")) continue;
            if (_backoff.TryGetValue(hostId, out var b) && _round < b.SkipUntilRound) continue;
            asked++;
            var r = await info.GetAsync(userId, hostId, HostInfoEndpoints.Status, false, ct);
            if (r is { State: "ok", Data: { } data } && !r.Stale) { trend.Add(hostId, HostTrend.Point(data, r.At ?? time.GetUtcNow())); _backoff.Remove(hostId); }
            else
            {
                var failures = (b.Failures) + 1;
                _backoff[hostId] = (failures, _round + 1 + Math.Min(12, 1 << Math.Min(failures - 1, 4)));      // 1, 2, 4, 8, hoechstens 12 Runden auslassen
            }
        }
        foreach (var gone in _backoff.Keys.Where(k => !links.IsOnline(k)).ToList()) _backoff.Remove(gone);
        return asked;
    }

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        try { await Task.Delay(TimeSpan.FromSeconds(30), time, stoppingToken); } catch (OperationCanceledException) { return; }
        while (!stoppingToken.IsCancellationRequested)
        {
            try { await RunOnceAsync(stoppingToken); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { log.LogWarning("Hosts-Verlauf: Runde fehlgeschlagen ({Type})", e.GetType().Name); }
            try { await Task.Delay(Every, time, stoppingToken); } catch (OperationCanceledException) { return; }
        }
    }
}
