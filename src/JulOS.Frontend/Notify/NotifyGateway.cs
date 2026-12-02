using System.Text;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Backend.Services;
using JulOS.Frontend.Ai;

namespace JulOS.Frontend.Notify;

/// <summary>
/// Meldungen von Apps (docs/SCOPE-HUB.md Teil d): <c>POST /api/apps/notify</c>. Zugang NUR mit dem Schluessel einer App mit dem Recht notify (Authorization: Bearer), ohne Cookie: die dritte Ausnahme von
/// "jede API hinter Sitzung" neben /api/ai/v1 und /api/mcp/v1; <see cref="Auth.ApiGuard"/> laesst genau diesen Pfad durch, das Tor prueft. Der Schluessel wird wie bei der KI-API geprueft (gleiche Sperre
/// nach falschen Schluesseln je Adresse, vor dem Vergleich). Die Zielgruppe sind nur Personen mit einer Rolle in DIESER App. Jede Person hat je App gewaehlt, ob die Meldungen ueber JulOS kommen oder
/// von der App selbst: bei "app" sendet JulOS nichts und sagt der App <c>delivered: "app"</c>. Jede Meldung steht im Sicherheitsverlauf (gesendet oder verworfen), nie ihr Text.
/// </summary>
internal sealed class NotifyGateway(AiGateway auth, AppLinkStore links, AppNotifyStore store, NotifyDedupe dedupe, PushService push, PushStore pushStore, SecurityAuditStore audit,
    HitCounter hits, TimeProvider time, ILogger<NotifyGateway> log)
{
    public const string Path = "/api/apps/notify";
    private static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    public static bool IsPath(PathString path) => path.Equals(Path);

    private static async Task Json<T>(HttpContext ctx, int status, T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-store";
        await ctx.Response.WriteAsync(JsonSerializer.Serialize(value, info), Encoding.UTF8);
    }

    private static Task Fail(HttpContext ctx, int status, string code, string message, int? retryAfter = null)
    {
        if (retryAfter is { } s) ctx.Response.Headers.RetryAfter = s.ToString();
        return Json(ctx, status, new NotifyErrorBody(new NotifyError(code, message)), NotifyJson.Default.NotifyErrorBody);
    }

    /// <summary>Der Verlauf: Zielgruppe und Ergebnis, nie der Text.</summary>
    private async Task Audit(AiApp app, string result, string audience)
    {
        try { await audit.AddAsync("app:" + app.Name, "app.notify", $"{result} {audience}", CancellationToken.None); }
        catch (Exception e) when (e is Npgsql.NpgsqlException or InvalidOperationException) { log.LogError(e, "App-Meldung: Verlauf konnte nicht geschrieben werden"); }
    }

    public async Task HandleAsync(HttpContext ctx)
    {
        var (app, failure) = await auth.AuthenticateAsync(ctx, scope: "notify");
        if (failure is not null) { await AiGateway.WriteFail(ctx, failure); return; }
        var ct = ctx.RequestAborted;
        if (ctx.Request.ContentLength is { } len && len > 8 * 1024) { await Fail(ctx, 413, "request_too_large", "Die Anfrage ist zu groß."); return; }
        if (ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = 8 * 1024;
        NotifyRequest? body;
        try { body = await JsonSerializer.DeserializeAsync(ctx.Request.Body, NotifyJson.Default.NotifyRequest, ct); }
        catch (Exception e) when (e is JsonException or BadHttpRequestException) { await Fail(ctx, 400, "bad_request", "Der Körper ist kein gültiges JSON."); return; }
        if (body is null) { await Fail(ctx, 400, "bad_request", "Der Körper fehlt."); return; }

        var (message, code, error) = NotifyRules.Check(body.Title, body.Body, body.Href, body.Audience?.Person, body.Audience?.Role, body.Dedupe);
        if (message is null) { await Fail(ctx, 400, code!, error!); return; }
        var audience = message.Person is { } p ? "person=" + p.ToString("N")[..8] : "role=" + message.Role;

        var link = await links.FindByAiAppAsync(app!.Id, ct);
        if (link is null || link.RevokedAt is not null) { await Fail(ctx, 403, "app_disabled", "Diese App ist nicht (mehr) mit JulOS verbunden."); return; }

        // Dieselbe Kennung wurde schon zugestellt: verworfen, und sie zaehlt nicht gegen die Grenze (gemerkt wird erst nach der Zustellung, unten)
        if (message.Dedupe is { } d && dedupe.Seen(app.Id, audience, d))
        {
            await Audit(app, "dropped:duplicate", audience);
            await Json(ctx, 200, new NotifyResponse([], "duplicate"), NotifyJson.Default.NotifyResponse);
            return;
        }
        if (!hits.Allow("notify-app:" + app.Id, NotifyRules.PerAppPerHour, Hour))
        {
            await Audit(app, "dropped:app_limit", audience);
            await Fail(ctx, 429, "rate_limited", $"Mehr als {NotifyRules.PerAppPerHour} Meldungen pro Stunde.", 600);
            return;
        }

        var people = link.OidcAppId is { } oidc ? await store.RecipientsAsync(oidc, message.Person, message.Role, ct) : [];
        if (people.Count == 0)
        {
            await Audit(app, "dropped:no_recipient", audience);
            await Json(ctx, 200, new NotifyResponse([], "no_recipient"), NotifyJson.Default.NotifyResponse);
            return;
        }

        var ownChoice = await store.AppChoosersAsync(app.Id, people, ct);
        var title = NotifyRules.Title(link.Name, message.Title);
        var url = NotifyRules.Join(link.Origin, message.Href);
        var payload = PushPayload.BuildApp(title, message.Body, url);
        var results = new List<NotifyResult>();
        foreach (var person in people)
        {
            string delivered;
            if (ownChoice.Contains(person)) delivered = "app";                                                  // die Person will die Meldungen von der App selbst: JulOS sendet nichts
            else if (AlertRules.InQuietHours(await pushStore.SettingsAsync(person, ct), time.GetUtcNow())) delivered = "quiet";      // zuerst die Ruhezeit: ein Verwerfen dort zaehlt nicht gegen die Grenze der Person
            else if (!hits.Allow($"notify-person:{app.Id:N}:{person:N}", NotifyRules.PerPersonPerHour, Hour)) delivered = "limit";
            else
            {
                var outcome = await push.SendAsync(person, payload, ct);
                delivered = outcome.Sent > 0 ? "hub" : outcome.Limited ? "limit" : outcome.Devices == 0 ? "none" : "failed";
            }

            results.Add(new NotifyResult(person.ToString(), delivered));
            await Audit(app, delivered is "hub" ? "sent" : delivered is "app" ? "app" : "dropped:" + delivered, audience);
        }

        // Die Kennung gilt als zugestellt, wenn mindestens eine Person die Meldung bekam oder bewusst nicht (ihre Wahl "von der App selbst", Ruhezeit); bei Grenze, keinem Geraet oder Fehler bleibt sie frei
        if (message.Dedupe is { } key && results.Any(x => x.Delivered is "hub" or "app" or "quiet")) dedupe.Record(app.Id, audience, key);
        await Json(ctx, 200, new NotifyResponse([.. results], null), NotifyJson.Default.NotifyResponse);
    }
}
