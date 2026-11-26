using System.Text;
using System.Text.Json;

namespace JulOS.Backend.Logic;

/// <summary>
/// Ein Eintrag der Push-Nachricht: Name des Hosts, Regel (security, disk, service, offline, reboot, test, proposal), Art (alert, ok) und Kennung des Hosts fuer den Sprung in die App.
/// Nur fuer die Regel "proposal" (ein Agent fragt nach einer Aktion, docs/MCP-PHASE2.md): Aktion als Code, Name des Zugangs, Zielname, Grund des Agenten (Text des Agenten, gekuerzt) und die Kennung des Vorschlags.
/// </summary>
public sealed record PushItem(string Host, string Rule, string Kind, Guid? HostId, string? Action = null, string? Client = null, string? Target = null, string? Reason = null, Guid? Proposal = null);

/// <summary>
/// Der Inhalt einer Push-Nachricht: nur Namen und Codes, keine Texte, keine Pfade, keine Ausgaben. Den lesbaren Text setzt der Service Worker auf dem Geraet in der Sprache des Geraets zusammen
/// (sw-push.js). So kennt auch der Push-Dienst (verschluesselt) und kein Log des Servers mehr als das.
/// </summary>
public static class PushPayload
{
    public const int MaxItems = 8, MaxName = 40, MaxReason = 120;

    public static byte[] Build(IReadOnlyList<PushItem> items)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteNumber("v", 1);
            w.WriteNumber("n", items.Count);                       // wie viele es insgesamt sind (die Liste ist gekuerzt)
            w.WriteStartArray("items");
            foreach (var i in items.Take(MaxItems))
            {
                w.WriteStartObject();
                w.WriteString("h", Clean(i.Host));
                w.WriteString("r", i.Rule);
                w.WriteString("k", i.Kind);
                if (i.HostId is { } id) w.WriteString("id", id);
                if (i.Action is not null) w.WriteString("a", Clean(i.Action));
                if (i.Client is not null) w.WriteString("c", Clean(i.Client));
                if (i.Target is not null) w.WriteString("t", Clean(i.Target));
                if (i.Reason is not null) w.WriteString("x", Clean(i.Reason, MaxReason));
                if (i.Proposal is { } pid) w.WriteString("p", pid);
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        return ms.ToArray();
    }

    private static string Clean(string name, int max = MaxName)
    {
        var s = new string([.. name.Where(c => !char.IsControl(c))]).Trim();
        return s.Length <= max ? s : s[..max];
    }
}
