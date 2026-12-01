using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Backend.Services;
using JulOS.Frontend.Ai;
using JulOS.Frontend.Auth;
using JulOS.Frontend.Oidc;
using Microsoft.Extensions.Primitives;

namespace JulOS.Frontend.Link;

/// <summary>Eigene Sperre fuer falsche Vorlagen am Austausch (wie die fuer falsche App-Schluessel, aber getrennt: die eine Sperre trifft die andere nicht).</summary>
internal sealed class LinkAuthLimiter(TimeProvider time)
{
    public AiAuthLimiter Inner { get; } = new(time);
}

/// <summary>
/// Eine App durch einmaliges Anmelden verbinden (docs/SCOPE-HUB.md Teil e). Drei Wege:
/// 1. <c>GET /apps/link</c>: die Seite fuer den Besitzer (Sitzung und frische Freigabe mit dem zweiten Faktor), zeigt den Ursprung der App und was sie bekommt.
/// 2. <c>POST /apps/link</c>: Verbinden oder Abbrechen von dieser Seite aus (eigener Origin, Sonderkopfzeile, Einmal-Zeichen der Sitzung, Freigabe verbraucht); antwortet mit der Adresse, zu der der Browser geht.
/// 3. <c>POST /api/apps/link/token</c>: der Server der App tauscht Code und Verifier gegen die Schluessel (ohne Sitzung: Code, Verifier und Rueckkehr-Adresse sind der Nachweis) und
///    <c>DELETE /api/apps/me</c>: die App entkoppelt sich mit ihrem Schluessel.
/// Die beiden letzten sind ausserhalb der Sitzung (<see cref="ApiGuard"/> laesst genau diese durch). JulOS ruft nie bei der App an und holt nichts von ihr.
/// </summary>
internal static class AppLinkEndpoints
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static string Ip(HttpContext c) => ClientAddress.Key(c.Connection.RemoteIpAddress);

    public const string TokenPath = "/api/apps/link/token", MePath = "/api/apps/me";

    /// <summary>Die zwei Wege ohne Sitzung unter /api (nur diese Methode und dieser Pfad).</summary>
    public static bool IsPath(PathString path, string method) =>
        (path.Equals(TokenPath) && HttpMethods.IsPost(method)) || (path.Equals(MePath) && HttpMethods.IsDelete(method));

    private static string? One(IEnumerable<KeyValuePair<string, StringValues>> source, string name)
    {
        foreach (var (k, v) in source) if (k == name) return v.Count == 1 ? v[0] : null;
        return null;
    }

    private static IResult Json<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info, int status = 200) =>
        Results.Text(JsonSerializer.Serialize(value, info), "application/json; charset=utf-8", System.Text.Encoding.UTF8, status);

    private static IResult Grant(string error, string text, int status) => Json(new LinkErrorBody(error, text), LinkJson.Default.LinkErrorBody, status);

    public static void MapAppLink(this IEndpointRouteBuilder app)
    {
        // ------------------------------------------------------------------ die Seite
        app.MapGet("/apps/link", async (HttpContext ctx, AuthService auth, OidcAppStore oidcApps, OidcService oidc, OidcIssuer issuer, AppLinkStore links, OidcFormTokens formTokens, HitCounter hits) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            var req = ctx.Request;
            if (!hits.Allow("app-link-page:" + Ip(ctx), 120, Minute)) return OidcPages.TooMany(req);
            var q = req.Query;
            var (r, error) = AppLinkRules.Check(One(q, "name"), One(q, "return"), One(q, "state"), One(q, "code_challenge"), One(q, "code_challenge_method"),
                One(q, "oidc_redirect"), One(q, "oidc_post_logout"), One(q, "oidc_backchannel_logout"), One(q, "oidc_roles"));
            if (r is null) return AppLinkPages.BadRequest(req, error!);

            var who = await ApiGuard.ResolveAsync(ctx, auth, rotate: true);
            // Das Cookie ist SameSite=Strict und kommt bei einem Aufruf von der App nicht mit: einmal von JulOS selbst neu laden (wie /oidc/authorize)
            if (who is null && One(q, "jb") != "1") return OidcPages.Bounce(req);
            if (who is null) return OidcPages.Login(req, r.Name, req.Path + req.QueryString, fresh: false);
            if (await oidcApps.OwnerIdAsync(ctx.RequestAborted) != who.UserId) return AppLinkPages.OwnerOnly(req);
            // Ohne frische Freigabe mit dem zweiten Faktor zeigt die Seite nur die Frage nach dem Code (die Freigabe wird hier nur gelesen, verbraucht erst beim Verbinden)
            if (!await auth.StepUpActiveAsync(who, ctx.RequestAborted)) return AppLinkPages.NeedStepUp(req, r.Origin);

            // Die Adresse fuer das Abmelden im Hintergrund: im lokalen Netz nur mit dem Haken; was nie erlaubt ist, macht die Anfrage ungueltig (nichts davon wird abgerufen)
            var offerPrivate = false; string? backProblem = null;
            if (r.WantsSignIn && r.OidcBackchannel is { } back)
            {
                var strict = OidcRules.BackchannelProblem(back, issuer.Value, allowPrivate: false);
                if (strict is not null)
                {
                    if (OidcRules.BackchannelProblem(back, issuer.Value, allowPrivate: true) is { } hard) backProblem = hard; else offerPrivate = true;
                }
            }
            if (backProblem is not null) return AppLinkPages.BadRequest(req, "oidc_backchannel_logout: " + backProblem);
            var existing = await links.FindByOriginAsync(r.Origin, ctx.RequestAborted);
            return AppLinkPages.Consent(req, r, existing, oidc.Ready && r.WantsSignIn, r.WantsSignIn && !oidc.Ready, offerPrivate, formTokens.Issue(who.Id));
        });

        // ------------------------------------------------------------------ Verbinden oder Abbrechen
        app.MapPost("/apps/link", async (HttpContext ctx, AuthService auth, OidcAppStore oidcApps, OidcService oidc, OidcIssuer issuer, AppLinkService service, AppLinkStore links, OidcFormTokens formTokens, HitCounter hits) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            var req = ctx.Request;
            IResult Msg(int status, string text) => Json(new LinkMessage(text), LinkJson.Default.LinkMessage, status);
            // wie jede schreibende Anfrage der Seite: Sonderkopfzeile und eigener Origin (der Browser schickt sie nur von JulOS aus; eine fremde Seite kann sie nicht setzen)
            if (req.Headers["X-JulOS"] != "1" || !ApiGuard.SameOrigin(req)) return Msg(403, "Anfrage abgelehnt.");
            var who = await ApiGuard.ResolveAsync(ctx, auth, rotate: true);
            if (who is null) return Msg(401, "Nicht angemeldet.");
            if (!hits.Allow("app-link-confirm:" + who.UserId, 30, Minute)) return Msg(429, "Zu viele Anfragen, bitte kurz warten.");
            if (ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = 16 * 1024;
            LinkConfirmRequest? body;
            try { body = await JsonSerializer.DeserializeAsync(req.Body, LinkJson.Default.LinkConfirmRequest, ctx.RequestAborted); }
            catch (Exception e) when (e is JsonException or BadHttpRequestException) { return Msg(400, "Ungültige Anfrage."); }
            if (body is null) return Msg(400, "Ungültige Anfrage.");
            if (await oidcApps.OwnerIdAsync(ctx.RequestAborted) != who.UserId) return Msg(403, "Nur der Eigentümer verbindet Apps.");
            if (!formTokens.Take(body.FormToken, who.Id)) return Msg(400, "Die Seite ist abgelaufen, bitte neu laden.");

            // Alles wird noch einmal geprueft: die Felder kommen aus dem Browser, nicht aus der ersten Anfrage der App
            var (r, error) = AppLinkRules.Check(body.Name, body.Return, body.State, body.CodeChallenge, "S256", body.OidcRedirect, body.OidcPostLogout, body.OidcBackchannelLogout, body.OidcRoles);
            if (r is null) return Msg(400, error!);

            if (body.Action == "deny")
                return Json(new LinkConfirmResponse(OidcRules.WithQuery(r.Return, ("error", "access_denied"), ("state", r.State))), LinkJson.Default.LinkConfirmResponse);
            if (body.Action != "link") return Msg(400, "Ungültige Anfrage.");

            // Verbinden braucht die frische Freigabe mit dem zweiten Faktor, auch bei ausgeschaltetem Schalter; sie wird hier verbraucht
            if (!await auth.StepUpFreshAsync(who, ctx.RequestAborted, always: true)) return Json(new LinkMessage("Bitte mit dem Code aus der Authenticator-App bestätigen."), LinkJson.Default.LinkMessage, 403);
            if (!links.CanSeal) return Msg(409, "Ohne Server-Schlüssel kann JulOS keine Schlüssel für die App bereithalten (JULOS_SECRET_KEY setzen).");

            var wantsSignIn = body.SignIn == true && r.WantsSignIn;
            if (wantsSignIn && !oidc.Ready) return Msg(409, "Die Anmeldung über JulOS ist nicht eingerichtet (Einstellungen, Sicherheit, öffentliche Adresse).");
            if (body.Ai != true && !wantsSignIn) return Msg(400, "Mindestens eines wählen: KI oder Anmelden.");
            var privateNet = false;
            if (wantsSignIn && r.OidcBackchannel is { } back)
            {
                privateNet = body.Private == true;
                if (OidcRules.BackchannelProblem(back, issuer.Value, privateNet) is { } p) return Msg(400, "oidc_backchannel_logout: " + p);
            }
            long? daily = body.Daily is > 0 ? body.Daily : null, monthly = body.Monthly is > 0 ? body.Monthly : null;
            if (body.Ai == true && AiRules.ValidateLimits(daily, monthly, 30) is { } limitProblem) return Msg(400, limitProblem);

            var hubBase = issuer.Value ?? $"{req.Scheme}://{req.Host}";
            string code;
            try { (code, _) = await service.LinkAsync(r, new LinkChoice(body.Ai == true, wantsSignIn, privateNet, daily, monthly), hubBase, issuer.Value, who.UserName, ctx.RequestAborted); }
            catch (InvalidOperationException e) when (e.Message == "name_taken") { return Msg(409, "Der Name der App ist bei JulOS schon vergeben."); }
            return Json(new LinkConfirmResponse(OidcRules.WithQuery(r.Return, ("code", code), ("state", r.State))), LinkJson.Default.LinkConfirmResponse);
        });

        // ------------------------------------------------------------------ der Austausch (ohne Sitzung)
        app.MapPost(TokenPath, async (HttpContext ctx, AppLinkStore links, AppLinkService service, OidcAppStore oidcApps, LinkAuthLimiter limiter, HitCounter hits) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            ctx.Response.Headers.Pragma = "no-cache";
            var ip = Ip(ctx);
            // Die Sperre gilt vor jedem Vergleich: eine gesperrte Adresse kommt auch mit dem richtigen Code nicht durch
            if (limiter.Inner.Blocked(ip) || !hits.Allow("app-link-token:" + ip, 60, Minute))
            {
                ctx.Response.Headers.RetryAfter = "60";
                return Grant("rate_limited", "Zu viele Versuche, bitte später wieder versuchen.", 429);
            }
            if (ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = 4 * 1024;
            LinkTokenRequest? body;
            try { body = await JsonSerializer.DeserializeAsync(ctx.Request.Body, LinkJson.Default.LinkTokenRequest, ctx.RequestAborted); }
            catch (Exception e) when (e is JsonException or BadHttpRequestException) { body = null; }

            async Task<IResult> Fail(string why)
            {
                limiter.Inner.Fail(ip);
                await service.AuditSystem("app.link.failed", why);       // nie der Code, der Verifier oder ein Schluessel
                return Grant("invalid_grant", "Der Code gilt nicht (mehr).", 400);
            }
            if (body?.Code is not { Length: > 0 and <= 200 } code) return await Fail("ohne Code");

            var (result, redeemed, linkId) = await links.RedeemAsync(OidcRules.Hash(code), body.CodeVerifier, body.Return, ctx.RequestAborted);
            if (result == AppLinkRedeem.Reused)
            {
                // Ein zweites Mal vorgelegt: was der Code geschaffen hat, wird widerrufen (RFC 6749 4.1.2)
                if (linkId is { } id && await links.FindAsync(id, ctx.RequestAborted) is { } link)
                {
                    await service.RevokeAsync(link, "code_reused", ctx.RequestAborted);
                    return await Fail($"Code wiederverwendet, widerrufen: {link.Name}");
                }
                return await Fail("Code wiederverwendet");
            }
            if (result != AppLinkRedeem.Ok || redeemed is null) return await Fail("Code, Verifier oder Adresse stimmen nicht");

            var payload = JsonSerializer.Deserialize(redeemed.PayloadJson, LinkJson.Default.LinkPayload)!;
            var response = new LinkTokenResponse(payload.AppId, payload.Scopes,
                payload.AiKey is { } key ? new LinkAiAccess(redeemed.HubBase + "/api/ai/v1", key) : null,
                payload.OidcClientSecret is { } secret && payload.OidcIssuer is { } iss && payload.OidcClientId is { } cid ? new LinkOidcAccess(iss, cid, secret) : null);
            var linked = await links.FindAsync(redeemed.LinkId, ctx.RequestAborted);
            await service.AuditSystem("app.link.done", linked is null ? null : $"{linked.Name} ({linked.Origin})");
            return Json(response, LinkJson.Default.LinkTokenResponse);
        });

        // ------------------------------------------------------------------ Entkoppeln durch die App
        app.MapDelete(MePath, async (HttpContext ctx, AiGateway gw, AppLinkService service) =>
        {
            // der Schluessel der App, wie bei der KI-API (gleiche Sperre bei falschen Schluesseln), aber auch ohne das Recht ai: eine App muss sich immer entkoppeln koennen
            var (caller, fail) = await gw.AuthenticateAsync(ctx, requireAi: false);
            if (fail is not null || caller is null) { await AiGateway.WriteFail(ctx, fail!); return; }
            await service.UnlinkAsync(caller, ctx.RequestAborted);
            ctx.Response.StatusCode = 204;
        });
    }
}
