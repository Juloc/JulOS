using System.Text;
using System.Text.Json;
using JulOS.Backend.Data;

namespace JulOS.Backend.Modules;

/// <summary>Was die Umgebung zu einem Modul sagt: die Stufe (off, read, control) und ob sie es ausdruecklich ausschaltet (JULOS_X=off oder ein unbekannter Wert).</summary>
public sealed record ModuleEnv(ModuleMode Mode, bool ForcedOff)
{
    public static readonly ModuleEnv Unset = new(ModuleMode.Off, false);

    public static ModuleEnv From(string? raw, ModuleMode parsed) => (raw?.Trim().ToLowerInvariant()) switch
    {
        null or "" => Unset,                                     // nicht gesetzt: der Schalter in der Datenbank entscheidet
        "off" => new(ModuleMode.Off, true),
        "read" or "control" => new(parsed, false),
        _ => new(ModuleMode.Off, true),                         // unbekannt: bleibt aus, wie bisher
    };
}

/// <summary>
/// Der Schalter der Module am Server (docs/SHELL-UMBAU.md Punkt 14, docs/MODULES.md): in der Datenbank (instance_settings "modules.switches", { "caddy": true, ... }),
/// umgelegt nur vom Eigentuemer mit dem zweiten Faktor. Die Umgebung gewinnt: JULOS_X=off haelt das Modul aus, egal was gespeichert ist. Gelesen wird bei jeder Anfrage aus dem
/// Speicher von <see cref="InstanceSettings"/>, also gilt ein Umlegen sofort, ohne Neustart (die Module lesen ihre Quellen ohnehin erst auf Anfrage).
/// </summary>
public sealed class ModuleSwitches(IReadOnlyDictionary<string, ModuleEnv> env, InstanceSettings settings)
{
    public const string Key = "modules.switches";
    public static readonly string[] Names = ["services", "caddy", "ddns"];

    /// <summary>
    /// Die Stufe, die gilt: von der Umgebung ausgeschaltet = aus; gespeichert aus = aus; gespeichert an = die Stufe der Umgebung, ohne eine nur lesen;
    /// nichts gespeichert = die Stufe der Umgebung (so wie vor dem Schalter).
    /// </summary>
    public static ModuleMode Effective(ModuleEnv env, bool? stored) =>
        env.ForcedOff ? ModuleMode.Off
        : stored switch { false => ModuleMode.Off, true => env.Mode == ModuleMode.Off ? ModuleMode.Read : env.Mode, null => env.Mode };

    public ModuleEnv Env(string name) => env.GetValueOrDefault(name) ?? ModuleEnv.Unset;

    public bool? Stored(string name) =>
        settings.GetElement(Key) is { ValueKind: JsonValueKind.Object } o && o.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;

    public ModuleMode Mode(string name) => Effective(Env(name), Stored(name));
    public bool On(string name) => Mode(name) != ModuleMode.Off;

    public async Task SetAsync(string name, bool on, CancellationToken ct = default)
    {
        if (!Names.Contains(name)) throw new ArgumentException("Unbekanntes Modul.", nameof(name));
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            foreach (var n in Names) if ((n == name ? on : Stored(n)) is { } v) w.WriteBoolean(n, v);
            w.WriteEndObject();
        }
        await settings.SetAsync(Key, Encoding.UTF8.GetString(ms.ToArray()), ct);
    }
}
