using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Backend.Services;

namespace JulOS.Frontend.Link;

/// <summary>Was der Besitzer auf der Seite angehakt hat.</summary>
internal sealed record LinkChoice(bool Ai, bool SignIn, bool PrivateNetwork, long? Daily, long? Monthly, bool Tools = false, Guid UserId = default, bool Notify = false);

/// <summary>
/// Verbinden und Widerrufen einer App (docs/SCOPE-HUB.md Teil e). Legt die Eintraege mit den vorhandenen Speichern an (Schluessel der App: AiAppStore, KI: der Eintrag in der KI-App, Anmelde-Zentrale: OidcAppStore), haelt die Zuordnung je Ursprung
/// in app_links und gibt den Einmal-Code aus. Ein erneutes Verbinden desselben Ursprungs erzeugt neue Schluessel an denselben Eintraegen; die alten gelten nicht mehr. Nie steht ein Schluessel oder
/// ein Code im Verlauf oder im Log.
/// </summary>
internal sealed class AppLinkService(AiAppStore ai, AiLinkService aiLink, OidcAppStore oidc, OidcFlowStore flow, AppLinkStore links, McpClientStore mcp, JulOS.Frontend.Mcp.TerminalShares shares, SecurityAuditStore audit, TimeProvider clock, ILogger<AppLinkService> log)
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

    /// <summary>
    /// Legt die Eintraege an (oder setzt die vorhandenen neu) und gibt den Code zurueck, der nur 60 Sekunden gilt. hubBase: die Adresse von JulOS, wie die App sie vom Browser her kennt.
    /// issuer: die Adresse der Anmelde-Zentrale (nur gebraucht, wenn angemeldet werden soll).
    /// </summary>
    public async Task<(string Code, bool Relinked)> LinkAsync(AppLinkRequest req, LinkChoice choice, string hubBase, string? issuer, string user, CancellationToken ct)
    {
        var existing = await links.FindByOriginAsync(req.Origin, ct);
        var name = existing?.Name ?? req.Name;
        Guid? aiId = null, oidcId = null;
        string? aiKey = null, clientId = null, clientSecret = null;
        var wantsSignIn = choice.SignIn && req.WantsSignIn;
        // KI gibt es nur ueber die KI-App (A6): ist die KI angehakt, bekommt die App ihren KI-Eintrag dort (der Schluessel kommt aus der Antwort der KI-App); der Schluessel bei JulOS traegt kein ai.
        // Ohne verbundene KI-App lehnt der Weg /connect den Haken schon ab; hier gilt er dann als nicht angehakt.
        var remote = choice.Ai && aiLink.Linked;
        Guid? remoteId = null; string? remoteKey = null, remoteBase = null;
        // Was nach dem Gelingen noch geschieht (Logout-Token); was bei einem Fehler zurueckgenommen wird, steht in undo (in umgekehrter Reihenfolge): kein Schluessel wird erneuert, den die App nie bekommt,
        // und kein Eintrag bleibt als Waise. (Zuweisungen von Rollen, die die App nicht mehr kennt, kommen dabei nicht zurueck.)
        var after = new List<Func<Task>>(); var undo = new List<Func<Task>>();

        try
        {
            // ---- KI-App: der Eintrag der App dort, zuerst (schlaegt es fehl, ist hier noch nichts veraendert); wird er nach einem spaeteren Fehler zurueckgenommen, entfernt undo ihn wieder ----
            var oldRemote = existing?.AiRemoteId;
            string[] remoteAllowed = ["codex", "openai", "anthropic"];
            if (remote)
            {
                var wanted = existing?.Name ?? req.Name;
                // beim erneuten Verbinden traegt der neue Eintrag kurz einen Hilfsnamen: der alte ist noch da (die System-API aendert keine Schluessel; sie legt an, aendert und entfernt)
                var temp = oldRemote is null ? null : $"{wanted} ·neu{Guid.NewGuid().ToString("N")[..6]}";
                var names = temp is not null ? [temp] : Names(req).Prepend(wanted).Distinct().ToArray();
                var made = await aiLink.CreateEntryAsync(names, remoteAllowed, choice.Daily, choice.Monthly, ct);
                remoteId = made.Id; remoteKey = made.Key; remoteBase = made.Base;
                var createdRemote = made.Id;
                undo.Add(async () => { try { await aiLink.DeleteEntryAsync(createdRemote, CancellationToken.None); } catch (AiRemoteException) { } });
            }

            // ---- Schluessel der App bei JulOS: immer (auch bei nur "Anmelden": ohne ihn koennte sich die App nicht selbst trennen) ----
            var oldAi = existing?.AiAppId is { } oa ? await ai.GetAsync(oa, ct) : null;
            // statements (docs/TOOL-STATEMENTS.md) is not a tick: the key of the app that JulOS is linked to as the AI app gets it, and no other key ever does (an old one is taken away when the app is not the AI app)
            var isAiApp = aiLink.IsAiApp(req.Origin);
            // What the request does not ask about stays as it was: an app that connects once for signing in and once more for tools (the base's two forms, "the centre" and "another app") must keep the first when the second comes.
            // Only a thing the request asks for and the person unticks goes away; unlinking removes the rest.
            var oldOidc = existing?.OidcAppId is { } oo ? await oidc.FindAsync(oo, ct) : null;
            var keepSignIn = !req.WantsSignIn && oldAi is not null && oldAi.Scopes.Contains("signin") && oldOidc is { Enabled: true };
            var keepTools = !req.Want.Contains("tools") && oldAi is not null && oldAi.Scopes.Contains("tools");
            var keepNotify = !req.Want.Contains("notify") && oldAi is not null && oldAi.Scopes.Contains("notify");
            string[] ticked = [.. (wantsSignIn || keepSignIn ? new[] { "signin" } : []), .. (keepTools || (choice.Tools && req.Want.Contains("tools")) ? new[] { "tools" } : []), .. (keepNotify || (choice.Notify && req.Want.Contains("notify")) ? new[] { "notify" } : []), .. (isAiApp ? new[] { "statements" } : [])];
            string[] keyScopes;
            if (oldAi is not null)
            {
                // die anderen Rechte des Schluessels (bindings) bleiben, signin, tools und notify gelten so, wie es jetzt angehakt ist
                keyScopes = [.. AiRules.Scopes.Where(sc => ticked.Contains(sc) || (sc is not ("signin" or "tools" or "notify" or "statements") && oldAi.Scopes.Contains(sc)))];
                var oldKey = await ai.KeyOfAsync(oldAi.Id, ct);
                undo.Add(async () =>
                {
                    await ai.SetScopesAsync(oldAi.Id, oldAi.Scopes, CancellationToken.None);
                    await ai.SetActiveAsync(oldAi.Id, oldAi.Active, CancellationToken.None);
                    if (oldKey is { } k) await ai.RestoreKeyAsync(oldAi.Id, k.Hash, k.Hint, CancellationToken.None);
                });
                await ai.SetScopesAsync(oldAi.Id, keyScopes, ct);
                await ai.SetActiveAsync(oldAi.Id, true, ct);
                aiKey = await ai.RotateKeyAsync(oldAi.Id, ct);
                aiId = oldAi.Id; name = oldAi.Name;
            }
            else
            {
                keyScopes = ticked;
                foreach (var candidate in Names(req))
                {
                    var (made, key) = await ai.CreateAsync(candidate, keyScopes, ct);
                    if (made is null) continue;
                    aiId = made.Id; aiKey = key; name = candidate;
                    var created = made.Id;
                    undo.Add(() => ai.DeleteAsync(created, CancellationToken.None));
                    break;
                }
                if (aiId is null) throw new InvalidOperationException("name_taken");
            }

            // ---- Werkzeuge fuer KI-Agenten (A5): der Besitzer der Zugaenge ueber die KI-App; ohne das Recht gehen sie mit dem Haken weg ----
            if (aiId is { } toolsApp)
            {
                if (keyScopes.Contains("tools")) await ai.SetOwnerAsync(toolsApp, choice.UserId, ct);
                else await RemoveViaClientsAsync(toolsApp, ct);
            }

            // ---- Anmelde-Zentrale: die App als Client mit ihren Rollen ----
            if (wantsSignIn)
            {
                string[] redirects = [req.SigninRedirect!], post = req.SigninPostLogout is null ? [] : [req.SigninPostLogout];
                if (oldOidc is not null)
                {
                    undo.Add(() => oidc.RestoreAsync(oldOidc, CancellationToken.None));
                    var done = await oidc.UpdateAsync(oldOidc.Id, oldOidc.Name, redirects, post, req.SigninBackchannel, req.SigninRoles!, choice.PrivateNetwork, ct) ?? throw new InvalidOperationException("oidc_update");
                    foreach (var dropped in done.Dropped) { var u = dropped; after.Add(() => flow.EnqueueLogoutsAsync(oldOidc.Id, u, "role_removed", clock.GetUtcNow(), CancellationToken.None)); }
                    clientSecret = await oidc.NewSecretAsync(oldOidc.Id, ct);
                    await oidc.SetEnabledAsync(oldOidc.Id, true, ct);
                    after.Add(() => flow.EnqueueLogoutsAsync(oldOidc.Id, null, "app_relinked", clock.GetUtcNow(), CancellationToken.None));       // Sitzungen mit dem alten Geheimnis enden
                    oidcId = oldOidc.Id; clientId = oldOidc.ClientId;
                }
                else
                {
                    foreach (var candidate in Names(req))
                    {
                        if (await oidc.CreateAsync(candidate, redirects, post, req.SigninBackchannel, req.SigninRoles!, choice.PrivateNetwork, ct) is not { } made) continue;
                        oidcId = made.App.Id; clientId = made.App.ClientId; clientSecret = made.Secret;
                        var created = made.App.Id;
                        undo.Add(() => oidc.DeleteAsync(created, CancellationToken.None));
                        break;
                    }
                    if (oidcId is null) throw new InvalidOperationException("name_taken");
                }
            }
            else if (oldOidc is not null && !keepSignIn)
            {
                undo.Add(() => oidc.RestoreAsync(oldOidc, CancellationToken.None));
                await RevokeOidcAsync(oldOidc.Id, null, ct);
                after.Add(() => flow.EnqueueLogoutsAsync(oldOidc.Id, null, "app_relinked", clock.GetUtcNow(), CancellationToken.None));
            }

            // der alte Eintrag in der KI-App geht (neu verbunden, oder die KI ist nicht mehr angehakt); danach bekommt der neue seinen richtigen Namen. Der alte laesst sich nicht zurueckholen: schlaegt ein
            // Schritt ab hier fehl, bleibt die App bis zum naechsten Verbinden ohne KI-Eintrag dort (selten: der Aufruf an die KI-App gelang eben noch).
            if (oldRemote is { } gone && aiLink.Linked)
            {
                await aiLink.DeleteEntryAsync(gone, ct);
                if (remote && remoteId is { } fresh) await aiLink.RenameEntryAsync(fresh, name, remoteAllowed, choice.Daily, choice.Monthly, ct);
            }
            var link = await links.SaveAsync(req.Origin, name, aiId, oidcId ?? oldOidc?.Id, req.Return, remoteId, ct);
            undo.Add(() => links.RestoreAsync(link.Id, existing, CancellationToken.None));
            var code = AppLinkRules.NewCode();
            var payload = new LinkPayload(link.Id, keyScopes, aiKey, oidcId is null ? null : issuer, clientId, clientSecret, remoteBase, remoteKey);
            await links.IssueCodeAsync(link.Id, OidcRules.Hash(code), req.Challenge, req.Return, hubBase, JsonSerializer.Serialize(payload, LinkJson.Default.LinkPayload), ct);
            foreach (var step in after) { try { await step(); } catch (Exception e) { log.LogError(e, "App verbinden: Nachbereitung fehlgeschlagen"); } }
            await Audit(user, existing is null ? "app.connect" : "app.reconnect", $"{name} ({req.Origin}) scopes={string.Join(",", keyScopes)} anmeldung={(oidcId is null ? "nein" : "ja")} ki={(remote ? "ki-app" : "nein")}");
            return (code, existing is not null);
        }
        catch
        {
            for (var i = undo.Count - 1; i >= 0; i--) { try { await undo[i](); } catch (Exception e) { log.LogError(e, "App verbinden: Rueckgaengig fehlgeschlagen"); } }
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

    /// <summary>Entfernt die Zugaenge ueber die KI-App, die zu diesem App-Schluessel gehoeren (Entkoppeln, Recht tools entzogen), samt ihren geteilten Terminals.</summary>
    private async Task RemoveViaClientsAsync(Guid appId, CancellationToken ct)
    {
        var ids = (await mcp.DeleteViaAsync(appId, ct)).ToHashSet();
        if (ids.Count > 0) await shares.EndWhereAsync(s => ids.Contains(s.ClientId), "deleted");
    }

    private async Task RevokeAiAsync(Guid id, CancellationToken ct)
    {
        await RemoveViaClientsAsync(id, ct);
        await ai.SetActiveAsync(id, false, ct);
        await ai.RotateKeyAsync(id, ct);                    // der neue Schluessel wird nirgends gezeigt: der alte gilt nicht mehr, einen neuen gibt es nur beim erneuten Verbinden
    }

    private async Task RevokeOidcAsync(Guid id, string? reason, CancellationToken ct)
    {
        await oidc.SetEnabledAsync(id, false, ct);
        await oidc.NewSecretAsync(id, ct);
        if (reason is not null) await flow.EnqueueLogoutsAsync(id, null, reason, clock.GetUtcNow(), ct);      // die Sitzungen der App bekommen ihr Logout-Token
    }

    /// <summary>
    /// Widerruft, was zu einer Verbindung gehoert: der Schluessel der App und die App in der Anmelde-Zentrale (gesperrt, neues unbekanntes Geheimnis, Sitzungen beendet). Die Eintraege bleiben
    /// sichtbar und gesperrt; ein erneutes Verbinden belebt sie. Rollen und Verbrauch gehen nicht verloren.
    /// </summary>
    public async Task RevokeAsync(AppLink link, string reason, CancellationToken ct)
    {
        if (link.AiAppId is { } a) await RevokeAiAsync(a, ct);
        if (link.OidcAppId is { } o) await RevokeOidcAsync(o, reason, ct);
        // der Eintrag der App in der KI-App wird dort entfernt; erreicht JulOS sie nicht, bleibt die Kennung stehen (das Entkoppeln hier geht trotzdem durch: es nimmt nur Macht weg) und der Verlauf sagt es
        if (link.AiRemoteId is { } remoteId)
        {
            try { await aiLink.DeleteEntryAsync(remoteId, ct); }
            catch (AiRemoteException e)
            {
                // nicht erreichbar: der Eintrag wird vorgemerkt und bei jedem naechsten Aufruf und stuendlich erneut zu entfernen versucht (AiLinkPendingWorker); der Verlauf sagt es
                await aiLink.AddPendingAsync(remoteId, ct);
                await AuditSystem("app.unconnect.ki-app", $"{link.Name}: Eintrag in der KI-App vorgemerkt, noch nicht entfernt ({e.Message})");
            }
            await links.ClearRemoteAsync(link.Id, ct);
        }
        await links.MarkRevokedAsync(link.Id, ct);
    }

    /// <summary>Entkoppeln durch die App selbst (DELETE /api/apps/me): ohne Verbindungszeile gibt es nur den Schluessel.</summary>
    public async Task UnlinkAsync(AiApp app, CancellationToken ct)
    {
        if (await links.FindByAiAppAsync(app.Id, ct) is { } link) { await RevokeAsync(link, "app_unlinked", ct); await AuditSystem("app.unconnect", $"{link.Name} ({link.Origin})"); }
        else { await RevokeAiAsync(app.Id, ct); await AuditSystem("app.unconnect", app.Name); }
    }
}
