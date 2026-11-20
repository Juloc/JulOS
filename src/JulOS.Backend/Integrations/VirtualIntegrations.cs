using JulOS.Backend.Modules;

namespace JulOS.Backend.Integrations;

/// <summary>
/// Caddy als Eintrag der Schicht: ein Adapter um das vorhandene <see cref="CaddyModule"/>, ohne Aenderung daran. Dieselben Abrufe und dieselbe Ampel wie die Karte "Heimnetz"
/// (Admin-API antwortet nicht: rot; ein Zertifikat abgelaufen oder kaputt: rot; laeuft in 14 Tagen ab: gelb; sonst gruen).
/// </summary>
public sealed class CaddyVirtual(CaddyModule caddy, ModuleSettings settings) : IVirtualIntegration
{
    public string Id => "caddy";
    public string Kind => "caddy";
    public string Name => "Caddy";
    public string Icon => "shield";
    public ModuleMode Mode => settings.Caddy.Mode;

    public async Task<IntegrationSnapshot> PollAsync(TimeProvider time, CancellationToken ct)
    {
        var health = await caddy.HealthAsync(ct);
        var certs = await caddy.CertificatesAsync(ct);
        var routes = await caddy.ReadAsync(ct);
        var checkedCerts = certs.Certificates.Where(c => c.State != "skipped").ToArray();
        var bad = checkedCerts.Count(c => c.State is "expired" or "error");
        var warn = checkedCerts.Count(c => c.State == "warn");
        var domains = routes.Routes.Select(r => r.Domain).Distinct().Count();

        var light = health.State == "down" ? "bad" : bad > 0 ? "bad" : warn > 0 ? "warn" : health.State == "up" ? "ok" : "idle";
        var state = health.State is "up" or "down" ? health.State : "unknown";
        IntegrationMetric[] metrics = [new("domains", domains, null, "plain"), new("certsAttention", warn + bad, null, "plain"), new("certsTotal", checkedCerts.Length, null, "plain")];
        return new IntegrationSnapshot(state, light, metrics, [], health.CheckedAt, health.Ms, []);
    }
}

/// <summary>DDNS als Eintrag der Schicht: Adapter um <see cref="DdnsMonitor"/>. In sync: gruen, nicht in sync: gelb, sonst grau (wie die Karte "Heimnetz").</summary>
public sealed class DdnsVirtual(DdnsMonitor ddns, ModuleSettings settings) : IVirtualIntegration
{
    public string Id => "ddns";
    public string Kind => "ddns";
    public string Name => "DDNS";
    public string Icon => "cloud";
    public ModuleMode Mode => settings.Ddns.Mode;

    public async Task<IntegrationSnapshot> PollAsync(TimeProvider time, CancellationToken ct)
    {
        var s = await ddns.GetAsync(ct);
        var light = s.State == "synced" ? "ok" : s.State == "notSynced" ? "warn" : "idle";
        var off = s.Hosts.Count(h => h.State != "synced");
        IntegrationMetric[] metrics = [new("names", s.Hosts.Length, null, "plain"), new("namesOff", off, null, "plain")];
        return new IntegrationSnapshot(s.State == "unknown" ? "unknown" : "up", light, metrics, [], s.CheckedAt, null, []);
    }
}
