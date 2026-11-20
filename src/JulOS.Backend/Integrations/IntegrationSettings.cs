using JulOS.Backend.Modules;

namespace JulOS.Backend.Integrations;

/// <summary>
/// Einstellungen der Integrationen aus der Umgebung des Servers (docs/INTEGRATIONS.md). Alles ist standardmaessig aus.
/// <c>JULOS_INTEGRATIONS_MAX</c> (off, read, control; Standard control, also keine zusaetzliche Grenze) deckelt alle Integrationen zugleich, <c>JULOS_&lt;ART&gt;</c> (zum Beispiel JULOS_DOCKER)
/// schaltet eine Art frei (Standard off). Die wirksame Obergrenze ist das Minimum aus beiden und dem, was die Art kann; die Oberflaeche kann die gespeicherte Stufe nur darunter setzen.
/// <c>JULOS_&lt;ART&gt;_URL</c> ist die Adresse einer Art mit Adresse aus der Umgebung (Docker: der Socket-Proxy). <c>JULOS_INTEGRATIONS_HOSTS</c> (sonst JULOS_ALLOWED_HOSTS) ist die Erlaubnisliste fuer alle Ziele.
/// </summary>
public sealed class IntegrationSettings(Func<string, string?> get)
{
    private static string Env(string kind) => "JULOS_" + kind.ToUpperInvariant();

    /// <summary>Globale Obergrenze. Ein unbekannter Wert gilt als off (sicherer als keine Grenze).</summary>
    public ModuleMode GlobalMax(List<string>? warnings = null)
    {
        var v = get("JULOS_INTEGRATIONS_MAX");
        if (string.IsNullOrWhiteSpace(v)) return ModuleMode.Control;
        return ModuleModes.Parse("JULOS_INTEGRATIONS_MAX", v, warnings ?? []);
    }

    /// <summary>Was der Betreiber fuer diese Art erlaubt (JULOS_&lt;ART&gt;), ohne die globale Grenze und ohne das Koennen der Art.</summary>
    public ModuleMode KindLevel(string kind, List<string>? warnings = null) => ModuleModes.Parse(Env(kind), get(Env(kind)), warnings ?? []);

    /// <summary>Adresse aus JULOS_&lt;ART&gt;_URL (nur Schema, Host, Port); null, wenn sie fehlt oder ungueltig ist.</summary>
    public Uri? Address(string kind, List<string>? warnings = null) => OutboundHttp.ParseHttpUrl(Env(kind) + "_URL", get(Env(kind) + "_URL"), warnings ?? [], rootOnly: true);

    public ServiceHosts Hosts() => new(get("JULOS_INTEGRATIONS_HOSTS"), get("JULOS_ALLOWED_HOSTS"));

    /// <summary>JULOS_DOCKER_LOGS: labelled (Standard, nur Container mit dem Label julos.logs=true) oder all.</summary>
    public bool DockerLogsForAll => string.Equals(get("JULOS_DOCKER_LOGS")?.Trim(), "all", StringComparison.OrdinalIgnoreCase);

    /// <summary>Wirksame Obergrenze einer Art: Minimum aus globaler Grenze, Betreiber-Schalter der Art und dem, was die Art kann.</summary>
    public ModuleMode Ceiling(string kind, ModuleMode adapterMax) => IntegrationLevels.Min(GlobalMax(), KindLevel(kind), adapterMax);
}
