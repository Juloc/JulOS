using System.Text;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Backend.Modules;

namespace JulOS.Backend.Services;

/// <summary>
/// Welche Apps der Familie JulOS in einem Fenster zeigen darf (docs/SHELL-UMBAU.md Punkt 14). Liest das about-Dokument jeder eingeschalteten App (hoechstens alle 5 Minuten,
/// 5 s Frist, keine Weiterleitung, 64 KB, ueber den Netzweg der Anmelde-Zentrale) und merkt sich die Antwort je App in instance_settings "family.embed", bis sich die Version
/// der App aendert (<see cref="EmbedRules.Decide"/>). Daraus kommt die Liste frame-src der CSP, die jede Antwort des Servers traegt; sie steht im Speicher.
/// </summary>
public sealed class FamilyEmbed(OidcAppStore apps, InstanceSettings settings, OidcHttp http, OidcIssuer issuer, TimeProvider clock)
{
    public const string Key = "family.embed";
    private volatile string _frameSrc = EmbedRules.FrameSrc([]);
    private readonly SemaphoreSlim _gate = new(1, 1);

    /// <summary>Die Anweisung frame-src fuer die CSP (Stand der letzten Pruefung)</summary>
    public string FrameSrc => _frameSrc;

    public IReadOnlyDictionary<Guid, EmbedConsent> Consents()
    {
        var all = new Dictionary<Guid, EmbedConsent>();
        if (settings.GetElement(Key) is not { ValueKind: JsonValueKind.Object } o) return all;
        foreach (var p in o.EnumerateObject())
            if (Guid.TryParse(p.Name, out var id) && p.Value.ValueKind == JsonValueKind.Object && p.Value.TryGetProperty("version", out var v) && v.ValueKind == JsonValueKind.String
                && p.Value.TryGetProperty("at", out var at) && at.TryGetDateTimeOffset(out var when))
                all[id] = new EmbedConsent(v.GetString()!, p.Value.TryGetProperty("hub", out var h) && h.ValueKind == JsonValueKind.True, when);
        return all;
    }

    /// <summary>
    /// Fragt die Apps, deren Antwort aelter als 5 Minuten ist (fetch: false nur die Liste der Herkuenfte neu, etwa nach Sperren oder Loeschen einer App), speichert, was sich
    /// geaendert hat, und setzt frame-src neu. Eine App, die nicht antwortet, behaelt ihre letzte Antwort (ohne eine: keine Zustimmung).
    /// </summary>
    public async Task RefreshAsync(bool fetch = true, CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var list = await apps.ListAsync(ct);
            var known = Consents();
            var next = new Dictionary<Guid, EmbedConsent>(known.Where(k => list.Any(a => a.Id == k.Key)));      // geloeschte Apps fallen weg
            var now = clock.GetUtcNow();
            if (fetch)
            {
                var due = list.Where(a => a.Enabled && EmbedRules.Origin(a.RedirectUris) is not null && (!known.TryGetValue(a.Id, out var c) || now - c.CheckedAt >= EmbedRules.Recheck)).ToList();
                var answers = await Task.WhenAll(due.Select(async a => (a.Id, About: await AboutAsync(a, ct))));
                foreach (var (id, about) in answers)
                    if (about is { } ab) next[id] = EmbedRules.Decide(known.GetValueOrDefault(id), ab.Version, ab.Hub, now);
            }
            if (!Same(known, next)) await settings.SetAsync(Key, Write(next), ct);
            _frameSrc = EmbedRules.FrameSrc(EmbedRules.FrameOrigins(list.Select(a => (a.Id, a.Enabled, EmbedRules.Origin(a.RedirectUris))), next));
        }
        finally { _gate.Release(); }
    }

    public bool Allowed(Guid id) => Consents().TryGetValue(id, out var c) && c.Hub;

    private async Task<(string Version, bool Hub)?> AboutAsync(OidcApp app, CancellationToken ct)
    {
        try
        {
            using var client = http.Create(OidcNetPolicy.For(app.BackchannelPrivate, issuer.Value));       // derselbe Netzweg wie die Abmeldung: private Adressen nur, wenn die App es erlaubt
            using var res = await client.GetAsync(EmbedRules.Origin(app.RedirectUris) + "/api/about", ct);
            if (!res.IsSuccessStatusCode) return null;
            return EmbedRules.ReadAbout(await OutboundHttp.ReadLimitedAsync(res, EmbedRules.MaxAboutBytes, ct));
        }
        catch (Exception e) when (e is HttpRequestException or TaskCanceledException or InvalidDataException) { return null; }
    }

    private static bool Same(IReadOnlyDictionary<Guid, EmbedConsent> a, IReadOnlyDictionary<Guid, EmbedConsent> b) =>
        a.Count == b.Count && a.All(kv => b.TryGetValue(kv.Key, out var o) && o == kv.Value);

    private static string Write(IReadOnlyDictionary<Guid, EmbedConsent> all)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            foreach (var (id, c) in all) { w.WritePropertyName(id.ToString()); w.WriteStartObject(); w.WriteString("version", c.Version); w.WriteBoolean("hub", c.Hub); w.WriteString("at", c.CheckedAt); w.WriteEndObject(); }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
