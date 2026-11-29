using System.Text.Json;

namespace JulOS.Backend.Logic;

/// <summary>Die Antwort einer App der Familie, ob JulOS sie in einem Fenster zeigen darf, fuer eine Version ihres about-Dokuments.</summary>
public sealed record EmbedConsent(string Version, bool Hub, DateTimeOffset CheckedAt);

/// <summary>
/// Apps der Familie in einem Fenster von JulOS (docs/SHELL-UMBAU.md Punkt 14): nur mit der Zustimmung der App, die sie in ihrem about-Dokument des Vertrags der Basis gibt
/// (~/projects/base/docs/CONTRACT.md: <c>"embed": { "hub": true }</c>, base 0.4.4). Reine Regeln, getestet in EmbedTests. Der Name des Feldes steht nur hier.
/// </summary>
public static class EmbedRules
{
    /// <summary>Das Feld im about-Dokument und darin der Schalter fuer den Hub (JulOS). Aendert die Basis den Namen, aendert er sich nur hier.</summary>
    public const string Field = "embed", HubField = "hub";
    public const int MaxAboutBytes = 64 * 1024, MaxVersionLength = 64;
    public static readonly TimeSpan Recheck = TimeSpan.FromMinutes(5);         // so lange darf about laut Vertrag zwischengespeichert werden (max-age=300)

    /// <summary>Version und Zustimmung aus dem about-Dokument; null, wenn es kein brauchbares Dokument ist (dann gilt keine Zustimmung).</summary>
    public static (string Version, bool Hub)? ReadAbout(byte[] json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("version", out var v) || v.ValueKind != JsonValueKind.String) return null;
            var version = v.GetString() ?? "";
            if (version.Length is 0 or > MaxVersionLength || version.Any(char.IsControl)) return null;
            var hub = root.TryGetProperty(Field, out var e) && e.ValueKind == JsonValueKind.Object && e.TryGetProperty(HubField, out var h) && h.ValueKind == JsonValueKind.True;
            return (version, hub);
        }
        catch (JsonException) { return null; }
    }

    /// <summary>
    /// Was JulOS sich merkt: eine Zustimmung gilt, bis sich die Version der App aendert; bei einer neuen Version zaehlt die neue Antwort. Ein Nein derselben Version wird
    /// spaeter noch zu einem Ja: die Basis sagt ja erst, wenn die App mit dem Hub verbunden ist (base 0.4.4), und das kann ohne neue Version geschehen.
    /// </summary>
    public static EmbedConsent Decide(EmbedConsent? previous, string version, bool hub, DateTimeOffset now) =>
        previous is not null && previous.Version == version ? previous with { Hub = previous.Hub || hub, CheckedAt = now } : new EmbedConsent(version, hub, now);

    /// <summary>
    /// Die Herkuenfte, die JulOS in einem Rahmen laden darf (CSP frame-src): genau die eingeschalteten, registrierten Apps mit Zustimmung, jede mit dem Ursprung ihrer ersten
    /// Ruecksprungadresse; sortiert und ohne Doppelte. Nichts sonst.
    /// </summary>
    public static string[] FrameOrigins(IEnumerable<(Guid Id, bool Enabled, string? Origin)> apps, IReadOnlyDictionary<Guid, EmbedConsent> consents) =>
        [.. apps.Where(a => a.Enabled && a.Origin is not null && consents.TryGetValue(a.Id, out var c) && c.Hub).Select(a => a.Origin!).Distinct(StringComparer.Ordinal).Order(StringComparer.Ordinal)];

    /// <summary>Die Anweisung frame-src der CSP: die Herkuenfte, oder 'none', wenn es keine gibt.</summary>
    public static string FrameSrc(string[] origins) => "frame-src " + (origins.Length > 0 ? string.Join(' ', origins) : "'none'");

    /// <summary>Der Ursprung einer App (Schema, Host, Port ihrer ersten Ruecksprungadresse), nur http und https.</summary>
    public static string? Origin(string[] redirectUris) =>
        redirectUris.Length > 0 && Uri.TryCreate(redirectUris[0], UriKind.Absolute, out var u) && (u.Scheme == Uri.UriSchemeHttps || u.Scheme == Uri.UriSchemeHttp)
            ? u.GetLeftPart(UriPartial.Authority) : null;
}
