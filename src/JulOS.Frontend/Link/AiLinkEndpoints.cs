using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Backend.Services;
using JulOS.Frontend.Auth;
using JulOS.Frontend.Oidc;
using static JulOS.Frontend.Oidc.OidcPages;

namespace JulOS.Frontend.Link;

/// <summary>
/// JulOS mit der KI-App verbinden (docs/AI-APP-PLAN.md A4). Hinter der Sitzung (und mit frischer Freigabe, StepUpPolicy "api/ai/**"): <c>GET /api/ai/link</c> (Stand), <c>POST /api/ai/link/start</c> (die Adresse der KI-App, zu der der Browser
/// geht), <c>DELETE /api/ai/link</c> (trennen). Ausserhalb von /api: <c>GET /settings/ai/link-return</c>, der Rueckweg von der KI-App. Er kommt von einer anderen Seite (das Cookie ist SameSite=Strict und kommt nicht mit), also laedt eine
/// kleine Seite ihn einmal von JulOS selbst neu (wie /connect). Er prueft Sitzung, Eigentuemer, state (nur im Speicher, an die Sitzung gebunden, einmal, 10 Minuten) und iss (muss die Adresse sein, zu der JulOS die Person geschickt hat).
/// </summary>
internal static class AiLinkEndpoints
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static string Ip(HttpContext c) => ClientAddress.Key(c.Connection.RemoteIpAddress);

    private static IResult Json<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info, int status = 200) =>
        Results.Text(JsonSerializer.Serialize(value, info), "application/json; charset=utf-8", System.Text.Encoding.UTF8, status);

    private static IResult Msg(int status, string text) => Json(new LinkMessage(text), LinkJson.Default.LinkMessage, status);

    public static void MapAiLink(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/ai/link", (HttpContext ctx, AiLinkService link) =>
        {
            var c = link.Config();
            return Json(new AiLinkStateDto(c is not null, c?.Public, c?.Inner, c?.Private ?? false, c?.LinkedAt, link.Pending().Count), LinkJson.Default.AiLinkStateDto);
        });

        app.MapPost("/api/ai/link/start", async (HttpContext ctx, AiLinkService link, OidcIssuer issuer, HitCounter hits) =>
        {
            var who = (SessionIdentity)ctx.Items[ApiGuard.IdentityKey]!;
            if (!hits.Allow("ai-link-start:" + who.UserId, 20, Minute)) return Msg(429, "Zu viele Anfragen, bitte kurz warten.");
            AiLinkStartRequest? body;
            try { body = await JsonSerializer.DeserializeAsync(ctx.Request.Body, LinkJson.Default.AiLinkStartRequest, ctx.RequestAborted); }
            catch (Exception e) when (e is JsonException or BadHttpRequestException) { return Msg(400, "Ungültige Anfrage."); }
            if (body is null) return Msg(400, "Ungültige Anfrage.");
            var julos = issuer.Value ?? $"{ctx.Request.Scheme}://{ctx.Request.Host}";       // die Adresse, die die KI-App wieder findet: die oeffentliche von JulOS
            var (location, error) = link.Start(who.Id, body.Url, body.Inner, body.Private == true, julos);
            return location is null ? Msg(400, error!) : Json(new AiLinkStartResponse(location), LinkJson.Default.AiLinkStartResponse);
        });

        app.MapDelete("/api/ai/link", async (HttpContext ctx, AiLinkService link) =>
        {
            var who = (SessionIdentity)ctx.Items[ApiGuard.IdentityKey]!;
            var reached = await link.UnlinkAsync(who.UserName, ctx.RequestAborted);
            return reached ? Results.NoContent() : Msg(200, "Getrennt. Die KI-App war nicht erreichbar; ihr Schlüssel dort bleibt, bis du ihn in der KI-App entfernst.");
        });

        // ------------------------------------------------------------------ der Rueckweg von der KI-App
        app.MapGet(AiLinkService.ReturnPath, async (HttpContext ctx, AuthService auth, OidcAppStore oidcApps, AiLinkService link, AiLinkFlows flows, HitCounter hits) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            var req = ctx.Request;
            if (!hits.Allow("ai-link-return:" + Ip(ctx), 60, Minute)) return TooMany(req);
            var who = await ApiGuard.ResolveAsync(ctx, auth, rotate: true);
            // das Cookie ist SameSite=Strict und kommt bei einem Aufruf von der KI-App nicht mit: einmal von JulOS selbst neu laden
            if (who is null && req.Query["jb"] != "1") return Bounce(req);
            if (who is null) return Login(req, "KI-App", req.Path + req.QueryString, fresh: false);
            if (await oidcApps.OwnerIdAsync(ctx.RequestAborted) != who.UserId) return AppLinkPages.OwnerOnly(req);

            // der Vorgang wird genommen (einmal, nur mit dieser Sitzung): jeder weitere Aufruf mit demselben state findet nichts
            string? One(string name) => req.Query.TryGetValue(name, out var v) && v.Count == 1 ? v[0] : null;
            var flow = flows.Take(One("state"), who.Id);
            IResult Page(int status, string de, string en) => Html(status, T(req, "KI-App verbinden", "Link the AI app"),
                $"<h1>{E(T(req, "KI-App verbinden", "Link the AI app"))}</h1><p>{E(T(req, de, en))}</p><p><a href=\"/\">{E(T(req, "Zurück zu JulOS", "Back to JulOS"))}</a></p>");
            if (flow is null) return Page(400, "Der Vorgang ist abgelaufen oder gehört nicht zu dieser Sitzung. Bitte in den Einstellungen noch einmal verbinden.", "The step has expired or does not belong to this session. Please link again in the settings.");
            if (One("error") is { } err) return Page(200, err == "access_denied" ? "Die KI-App wurde nicht verbunden (abgebrochen)." : "Die KI-App hat die Verbindung abgelehnt.", err == "access_denied" ? "The AI app was not linked (cancelled)." : "The AI app refused.");
            // iss: die Adresse, zu der JulOS die Person geschickt hat (RFC 9207); ein Code einer anderen Stelle wird nie getauscht
            if (One("iss") is not { } iss || AiLinkService.Origin(iss) != flow.Public) return Page(400, "Die Antwort kommt nicht von der KI-App, zu der JulOS dich geschickt hat.", "The answer does not come from the AI app JulOS sent you to.");
            if (One("code") is not { Length: > 0 and <= 200 } code) return Page(400, "Die Antwort der KI-App enthält keinen Code.", "The answer of the AI app has no code.");
            var problem = await link.CompleteAsync(who.UserName, flow, code, ctx.RequestAborted);
            return problem is null
                ? Page(200, "Die KI-App ist verbunden. Apps, die du bei JulOS mit KI verbindest, bekommen jetzt ihren Eintrag dort.", "The AI app is linked. Apps you link at JulOS with AI now get their entry there.")
                : Page(502, problem, problem);
        });
    }
}
