using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Backend.Services;
using JulOS.Frontend.Ai;

namespace JulOS.Frontend.Link;

/// <summary>Was der Besitzer auf der Seite angehakt hat.</summary>
internal sealed record LinkChoice(bool Ai, bool SignIn, bool PrivateNetwork, long? Daily, long? Monthly);

/// <summary>
/// Verbinden und Widerrufen einer App (docs/SCOPE-HUB.md Teil e). Legt die Eintraege mit den vorhandenen Speichern an (KI: AiAppStore, Anmelde-Zentrale: OidcAppStore), haelt die Zuordnung je Ursprung
/// in app_links und gibt den Einmal-Code aus. Ein erneutes Verbinden desselben Ursprungs erzeugt neue Schluessel an denselben Eintraegen; die alten gelten nicht mehr. Nie steht ein Schluessel oder
/// ein Code im Verlauf oder im Log.
/// </summary>
internal sealed class AppLinkService(AiAppStore ai, AiRegistry registry, OidcAppStore oidc, OidcFlowStore flow, AppLinkStore links, SecurityAuditStore audit, TimeProvider clock, ILogger<AppLinkService> log)
{
    public const long DefaultDaily = 200_000, DefaultMonthly = 2_000_000;

    private async Task Audit(string user, string evt, string? detail)
    {
        log.LogWarning("App verbinden: {Event} von {User}{Detail}", evt, user, detail is null ? "" : ": " + detail);
        try { await audit.AddAsync(user, evt, detail, CancellationToken.None); }
        catch (Exception e) { log.LogError(e, "Verlauf der Sicherheit konnte nicht geschrieben werden"); }
    }

    /// <summary>Fuer Systemereignisse ohne Person (fehlgeschlagener Austausch, Entkoppeln durch die App): nur Name und Ereignis, nie ein Schluessel oder Code.</summary>
    public Task AuditSystem(string evt, string? detail) => Audit("app-link", evt, detail);

    private string[] Allowed() => registry.Get(AiRules.FakeId) is not null ? [.. AiRules.ProviderIds, AiRules.FakeId] : AiRules.ProviderIds;

    /// <summary>
    /// Legt die Eintraege an (oder setzt die vorhandenen neu) und gibt den Code zurueck, der nur 60 Sekunden gilt. hubBase: die Adresse von JulOS, wie die App sie vom Browser her kennt.
    /// issuer: die Adresse der Anmelde-Zentrale (nur gebraucht, wenn angemeldet werden soll).
    /// </summary>
    public async Task<(string Code, bool Relinked)> LinkAsync(AppLinkRequest req, LinkChoice choice, string hubBase, string? issuer, string user, CancellationToken ct)
    {
        var existing = await links.FindByOriginAsync(req.Origin, ct);
        var name = req.Name;
        Guid? aiId = null, oidcId = null;
        string? aiKey = null, clientId = null, clientSecret = null;
        var createdAi = false;

        try
        {
            // ---- KI: ein Eintrag mit dem Schluessel der App ----
            var oldAi = existing?.AiAppId is { } oa ? await ai.GetAsync(oa, ct) : null;
            if (choice.Ai)
            {
                if (oldAi is not null)
                {
                    await ai.UpdateAsync(oldAi.Id, oldAi.Name, oldAi.Allowed, choice.Daily, choice.Monthly, oldAi.RatePerMinute, oldAi.AllowFiles, ["ai"], ct);
                    await ai.SetActiveAsync(oldAi.Id, true, ct);
                    aiKey = await ai.RotateKeyAsync(oldAi.Id, ct);
                    aiId = oldAi.Id; name = oldAi.Name;
                }
                else
                {
                    foreach (var candidate in Names(req))
                    {
                        var (made, key) = await ai.CreateAsync(candidate, Allowed(), choice.Daily, choice.Monthly, 30, false, ["ai"], ct);
                        if (made is null) continue;
                        aiId = made.Id; aiKey = key; name = candidate; createdAi = true;
                        break;
                    }
                    if (aiId is null) throw new InvalidOperationException("name_taken");
                }
            }
            else if (oldAi is not null) await RevokeAiAsync(oldAi.Id, ct);       // nicht mehr angehakt: der alte Schluessel gilt nicht mehr

            // ---- Anmelde-Zentrale: die App als Client mit ihren Rollen ----
            var oldOidc = existing?.OidcAppId is { } oo ? await oidc.FindAsync(oo, ct) : null;
            if (choice.SignIn && req.WantsSignIn)
            {
                string[] redirects = [req.SigninRedirect!], post = req.SigninPostLogout is null ? [] : [req.SigninPostLogout];
                if (oldOidc is not null)
                {
                    var done = await oidc.UpdateAsync(oldOidc.Id, oldOidc.Name, redirects, post, req.SigninBackchannel, req.SigninRoles!, choice.PrivateNetwork, ct)
                        ?? throw new InvalidOperationException("oidc_update");
                    foreach (var dropped in done.Dropped) await flow.EnqueueLogoutsAsync(oldOidc.Id, dropped, "role_removed", clock.GetUtcNow(), ct);
                    clientSecret = await oidc.NewSecretAsync(oldOidc.Id, ct);
                    await oidc.SetEnabledAsync(oldOidc.Id, true, ct);
                    await flow.EnqueueLogoutsAsync(oldOidc.Id, null, "app_relinked", clock.GetUtcNow(), ct);       // Sitzungen mit dem alten Geheimnis enden
                    oidcId = oldOidc.Id; clientId = oldOidc.ClientId;
                }
                else
                {
                    foreach (var candidate in Names(req))
                    {
                        if (await oidc.CreateAsync(candidate, redirects, post, req.SigninBackchannel, req.SigninRoles!, choice.PrivateNetwork, ct) is not { } made) continue;
                        oidcId = made.App.Id; clientId = made.App.ClientId; clientSecret = made.Secret;
                        break;
                    }
                    if (oidcId is null) throw new InvalidOperationException("name_taken");
                }
            }
            else if (oldOidc is not null) await RevokeOidcAsync(oldOidc.Id, "app_relinked", ct);

            var link = await links.SaveAsync(req.Origin, name, aiId, oidcId, ct);
            var code = AppLinkRules.NewCode();
            var scopes = choice.Ai ? new[] { "ai" } : [];
            var payload = new LinkPayload(link.Id, scopes, aiKey, oidcId is null ? null : issuer, clientId, clientSecret);
            await links.IssueCodeAsync(link.Id, OidcRules.Hash(code), req.Challenge, req.Return, hubBase, JsonSerializer.Serialize(payload, LinkJson.Default.LinkPayload), ct);
            await Audit(user, existing is null ? "app.connect" : "app.reconnect", $"{name} ({req.Origin}) ai={(choice.Ai ? "ja" : "nein")} anmeldung={(oidcId is null ? "nein" : "ja")}");
            return (code, existing is not null);
        }
        catch
        {
            // ein halb angelegter Zugang bleibt nicht liegen: was dieser Aufruf neu angelegt hat, wird wieder entfernt
            if (createdAi && aiId is { } id && existing?.AiAppId != id) await ai.DeleteAsync(id, CancellationToken.None);
            throw;
        }
    }

    /// <summary>Der Name der App, dann mit Adresse, dann nummeriert: die Namen sind in beiden Listen eindeutig.</summary>
    private static IEnumerable<string> Names(AppLinkRequest req)
    {
        var host = Uri.TryCreate(req.Origin, UriKind.Absolute, out var u) ? u.Authority : req.Origin;
        var baseName = req.Name.Length > OidcRulesMax ? req.Name[..OidcRulesMax] : req.Name;
        yield return baseName;
        var withHost = $"{baseName} ({host})";
        yield return withHost.Length > OidcRulesMax ? withHost[^OidcRulesMax..] : withHost;
        for (var i = 2; i < 20; i++) yield return $"{baseName} {i}";
    }

    private const int OidcRulesMax = 60;

    private async Task RevokeAiAsync(Guid id, CancellationToken ct)
    {
        await ai.SetActiveAsync(id, false, ct);
        await ai.RotateKeyAsync(id, ct);                    // der neue Schluessel wird nirgends gezeigt: der alte gilt nicht mehr, einen neuen gibt es nur beim erneuten Verbinden
    }

    private async Task RevokeOidcAsync(Guid id, string reason, CancellationToken ct)
    {
        await oidc.SetEnabledAsync(id, false, ct);
        await oidc.NewSecretAsync(id, ct);
        await flow.EnqueueLogoutsAsync(id, null, reason, clock.GetUtcNow(), ct);      // die Sitzungen der App bekommen ihr Logout-Token
    }

    /// <summary>
    /// Widerruft, was zu einer Verbindung gehoert: der Schluessel der App und die App in der Anmelde-Zentrale (gesperrt, neues unbekanntes Geheimnis, Sitzungen beendet). Die Eintraege bleiben
    /// sichtbar und gesperrt; ein erneutes Verbinden belebt sie. Rollen und Verbrauch gehen nicht verloren.
    /// </summary>
    public async Task RevokeAsync(AppLink link, string reason, CancellationToken ct)
    {
        if (link.AiAppId is { } a) await RevokeAiAsync(a, ct);
        if (link.OidcAppId is { } o) await RevokeOidcAsync(o, reason, ct);
        await links.MarkRevokedAsync(link.Id, ct);
    }

    /// <summary>Entkoppeln durch die App selbst (DELETE /api/apps/me): ohne Verbindungszeile gibt es nur den Schluessel.</summary>
    public async Task UnlinkAsync(AiApp app, CancellationToken ct)
    {
        if (await links.FindByAiAppAsync(app.Id, ct) is { } link) { await RevokeAsync(link, "app_unlinked", ct); await AuditSystem("app.unconnect", $"{link.Name} ({link.Origin})"); }
        else { await RevokeAiAsync(app.Id, ct); await AuditSystem("app.unconnect", app.Name); }
    }
}
