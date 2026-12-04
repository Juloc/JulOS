using System.Text;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Frontend.Auth;
using JulOS.Frontend.Mcp;

namespace JulOS.Frontend.Link;

/// <summary>
/// Die Schluessel der verbundenen Apps in den Einstellungen, <c>/api/ai/apps</c> (der Pfad stammt aus der Zeit der KI in JulOS; Teil A6): auflisten, Rechte aendern, sperren, entfernen. Wie alles hinter ApiGuard
/// (Sitzung, Origin); jede Aenderung verlangt die frische Freigabe mit dem zweiten Faktor (StepUpPolicy) und steht im Sicherheitsverlauf. Neue Schluessel gibt es nur durch das Verbinden einer App.
/// </summary>
internal static class AppKeyEndpoints
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private static IResult Error(int status, string message, string code = "invalid") =>
        Results.Text(JsonSerializer.Serialize(new ErrorBody(message, Code: code), AppKeyJson.Default.ErrorBody), "application/json", Encoding.UTF8, status);

    public static void MapAppKeys(this IEndpointRouteBuilder app)
    {
        var log = app.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Apps");
        SessionIdentity Who(HttpContext ctx) => (SessionIdentity)ctx.Items[ApiGuard.IdentityKey]!;

        async Task Audit(SecurityAuditStore audit, HttpContext ctx, string evt, string? detail = null)
        {
            log.LogWarning("App: {Event} von {User}{Detail}", evt, Who(ctx).UserName, detail is null ? "" : ": " + detail);
            try { await audit.AddAsync(Who(ctx).UserName, evt, detail, CancellationToken.None); }
            catch (Exception e) { log.LogError(e, "Verlauf der Apps konnte nicht geschrieben werden"); }
        }

        bool Limited(HttpContext ctx, HitCounter hits) => !hits.Allow("app-key-write:" + Who(ctx).UserId, 30, Minute);
        IResult TooMany() => Error(429, "Zu viele Anfragen, bitte kurz warten.", "rate_limited");

        app.MapGet("/api/ai/apps", async (HttpContext ctx, AiAppStore apps, AppLinkStore links) =>
        {
            var list = new List<AppKeyDto>();
            foreach (var a in await apps.ListAsync(ctx.RequestAborted))
            {
                var link = await links.FindByAiAppAsync(a.Id, ctx.RequestAborted);
                list.Add(new AppKeyDto(a.Id, a.Name, a.KeyHint, a.Active, a.Scopes, a.CreatedAt, a.LastUsedAt, link?.Origin, link?.AiRemoteId is not null));
            }
            return Results.Text(JsonSerializer.Serialize(new AppKeyListDto([.. list]), AppKeyJson.Default.AppKeyListDto), "application/json; charset=utf-8", Encoding.UTF8, 200);
        });

        // Die Rechte des Schluessels aendern (die Haken beim Verbinden); der Name bleibt (er gehoert zur Verbindung)
        app.MapPut("/api/ai/apps/{id:guid}", async (Guid id, AppScopesRequest body, HttpContext ctx, AiAppStore apps, SecurityAuditStore audit, HitCounter hits, AppInstallStore installs) =>
        {
            if (Limited(ctx, hits)) return TooMany();
            var (scopes, problem) = AiRules.ValidateScopes(body.Scopes);
            if (scopes is null) return Error(400, problem!, "bad_scopes");
            if (await apps.GetAsync(id, ctx.RequestAborted) is not { } existing) return Error(404, "App nicht gefunden.", "not_found");
            // statements (docs/TOOL-STATEMENTS.md) is not an editable tick: the page does not list it, so a save must not drop it, and a save must not grant it either. It is given only to the key of the AI app, when that app is
            // linked (AppLinkService and AiLinkService); here it stays as it is stored.
            // apps.install (the Docker app may ask for install codes, docs/SCOPE-HUB.md "5.2 install link") is set only by the field install (true or false); left out, it stays as stored. No page lists it yet.
            scopes = [.. AiRules.Scopes.Where(sc => sc == "statements" ? existing.Scopes.Contains(sc) : sc == AppInstallRules.IssueScope ? (body.Install ?? existing.Scopes.Contains(sc)) : scopes.Contains(sc))];
            if (!await apps.SetScopesAsync(id, scopes, ctx.RequestAborted)) return Error(404, "App nicht gefunden.", "not_found");
            if (!scopes.Contains(AppInstallRules.IssueScope)) await installs.DeleteUnusedAsync(id, ctx.RequestAborted);      // codes of a key that may not issue any more
            if (scopes.Contains("tools") && await apps.OwnerOfAsync(id, ctx.RequestAborted) is null) await apps.SetOwnerAsync(id, Who(ctx).UserId, ctx.RequestAborted);      // ihm gehoeren die Zugaenge ueber die KI-App
            await Audit(audit, ctx, "ai.app.edit", existing.Name + " scopes=" + string.Join(",", scopes));
            return Results.NoContent();
        });

        app.MapPut("/api/ai/apps/{id:guid}/active", async (Guid id, ActiveRequest body, HttpContext ctx, AiAppStore apps, SecurityAuditStore audit, HitCounter hits, McpClientStore mcpClients, TerminalShares shares, AppInstallStore installs) =>
        {
            if (Limited(ctx, hits)) return TooMany();
            if (body.Active is not { } active) return Error(400, "active fehlt.");
            if (!await apps.SetActiveAsync(id, active, ctx.RequestAborted)) return Error(404, "App nicht gefunden.", "not_found");
            await Audit(audit, ctx, active ? "ai.app.unblock" : "ai.app.block", (await apps.GetAsync(id, ctx.RequestAborted))?.Name);
            if (!active)
            {
                await installs.DeleteUnusedAsync(id, ctx.RequestAborted);
                // Ein gesperrter App-Schluessel sperrt alle Zugaenge ueber die KI-App (das Werkzeug-Tor lehnt sie ab): auch ihre geteilten Terminals enden
                var via = (await mcpClients.ListAsync(ctx.RequestAborted)).Where(c => c.ViaAppId == id).Select(c => c.Id).ToHashSet();
                if (via.Count > 0) await shares.EndWhereAsync(s => via.Contains(s.ClientId), "blocked");
            }
            return Results.NoContent();
        });

        app.MapDelete("/api/ai/apps/{id:guid}", async (Guid id, HttpContext ctx, AiAppStore apps, SecurityAuditStore audit) =>
        {
            var name = (await apps.GetAsync(id, ctx.RequestAborted))?.Name;
            if (!await apps.DeleteAsync(id, ctx.RequestAborted)) return Error(404, "App nicht gefunden.", "not_found");
            await Audit(audit, ctx, "ai.app.delete", name);
            return Results.NoContent();
        });
    }
}
