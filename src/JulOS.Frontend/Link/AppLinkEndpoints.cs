using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Backend.Services;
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
/// 1. <c>GET /connect</c>: die Seite fuer den Besitzer (Sitzung und frische Freigabe mit dem zweiten Faktor), zeigt den Ursprung der App und was sie bekommt.
/// 2. <c>POST /connect</c>: Verbinden oder Abbrechen von dieser Seite aus (eigener Origin, Sonderkopfzeile, Einmal-Zeichen der Sitzung, Freigabe verbraucht); antwortet mit der Adresse, zu der der Browser geht.
/// 3. <c>POST /api/connect/token</c>: der Server der App tauscht Code und Verifier gegen die Schluessel (ohne Sitzung: Code, Verifier und Rueckkehr-Adresse sind der Nachweis) und
///    <c>DELETE /api/connect/me</c>: die App entkoppelt sich mit ihrem Schluessel.
/// Die beiden letzten sind ausserhalb der Sitzung (<see cref="ApiGuard"/> laesst genau diese durch). JulOS ruft nie bei der App an und holt nichts von ihr.
/// </summary>
internal static class AppLinkEndpoints
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static string Ip(HttpContext c) => ClientAddress.Key(c.Connection.RemoteIpAddress);

    public const string TokenPath = "/api/connect/token", MePath = "/api/connect/me";

    /// <summary>Die zwei Wege ohne Sitzung unter /api (nur diese Methode und dieser Pfad).</summary>
    public static bool IsPath(PathString path, string method) =>
        (path.Equals(TokenPath) && HttpMethods.IsPost(method)) || (path.Equals(MePath) && HttpMethods.IsDelete(method)) || AppInstallEndpoints.IsPath(path, method);

    private static string? One(IEnumerable<KeyValuePair<string, StringValues>> source, string name)
    {
        foreach (var (k, v) in source) if (k == name) return v.Count == 1 ? v[0] : null;
        return null;
    }

    private static IResult Json<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info, int status = 200) =>
        Results.Text(JsonSerializer.Serialize(value, info), "application/json; charset=utf-8", System.Text.Encoding.UTF8, status);

    /// <summary>The answer of an exchange (shared with the install grant, docs/SCOPE-HUB.md "5.2 install link").</summary>
    internal static LinkTokenResponse Response(LinkPayload payload, string hubBase) => new(payload.AppId, payload.Scopes, payload.AiKey, hubBase,
        payload.ClientSecret is { } secret && payload.Issuer is { } issuerUrl && payload.ClientId is { } cid ? new LinkSignin(issuerUrl, cid, secret) : null,
        payload.RemoteAiBase is { } rb ? (payload.RemoteKept ? new LinkAi(rb, null, true) : payload.RemoteAiKey is { } rk ? new LinkAi(rb, rk) : null) : null,
        payload.KeyKept ? true : null);

    /// <summary>Fehler in der Form {error:{code,message}} (wie an den anderen Toren ohne Cookie).</summary>
    private static IResult Grant(string code, string text, int status) => Results.Text(JsonSerializer.Serialize(new AiErrorBody(new AiErrorDto(code, text)), AppKeyJson.Default.AiErrorBody), "application/json; charset=utf-8", System.Text.Encoding.UTF8, status);

    /// <summary>Die Meldungen der Grenzen der KI (fuer den Eintrag in der KI-App) kommen aus den Regeln (deutsch); die Seite zeigt sie in ihrer Sprache.</summary>
    private static string LimitEnglish(string de) => de switch
    {
        "Ein Budget muss größer als 0 sein (leer lassen für keine Grenze)." => "A budget must be greater than 0 (leave empty for no limit).",
        "Das Tagesbudget darf nicht größer sein als das Monatsbudget." => "The daily budget must not be larger than the monthly budget.",
        _ => de,
    };

    public static void MapAppLink(this IEndpointRouteBuilder app)
    {
        app.MapAppInstall();       // the Docker app asks for install codes (5.2 install link)
        app.MapAiLink();           // JulOS mit der KI-App verbinden (A4): Stand, Start, Trennen hinter der Sitzung und der Rueckweg
        // ------------------------------------------------------------------ die Seite
        app.MapGet("/connect", async (HttpContext ctx, AuthService auth, OidcAppStore oidcApps, OidcService oidc, OidcIssuer issuer, AppLinkStore links, AiAppStore aiApps, AiLinkService aiLink, OidcFormTokens formTokens, HitCounter hits) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            var req = ctx.Request;
            if (!hits.Allow("app-link-page:" + Ip(ctx), 120, Minute)) return OidcPages.TooMany(req);
            await links.SweepAsync(ctx.RequestAborted);
            var q = req.Query;
            var (r, error) = AppLinkRules.Check(One(q, "app"), One(q, "return"), One(q, "want"), One(q, "state"), One(q, "code_challenge"), One(q, "code_challenge_method"),
                One(q, "signin_redirect"), One(q, "signin_post_logout"), One(q, "signin_backchannel_logout"), One(q, "signin_roles"), One(q, "newKey"));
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
            if (r.WantsSignIn && r.SigninBackchannel is { } back)
            {
                var strict = OidcRules.BackchannelProblem(back, issuer.Value, allowPrivate: false);
                if (strict is not null)
                {
                    if (OidcRules.BackchannelProblem(back, issuer.Value, allowPrivate: true) is { } hard) backProblem = hard; else offerPrivate = true;
                }
            }
            if (backProblem is not null) return AppLinkPages.BadRequest(req, "signin_backchannel_logout: " + backProblem);
            var existing = await links.FindByOriginAsync(r.Origin, ctx.RequestAborted);
            var keptScopes = existing is { RevokedAt: null, AiAppId: { } kid } && await aiApps.GetAsync(kid, ctx.RequestAborted) is { Active: true } kept ? kept.Scopes : null;       // null: kein gueltiger Schluessel, es gibt einen neuen
            return AppLinkPages.Consent(req, r, existing, keptScopes, oidc.Ready && r.WantsSignIn, r.WantsSignIn && !oidc.Ready, offerPrivate, aiLink.Linked, formTokens.Issue(who.Id));
        });

        // ------------------------------------------------------------------ Verbinden oder Abbrechen
        app.MapPost("/connect", async (HttpContext ctx, AuthService auth, OidcAppStore oidcApps, OidcService oidc, OidcIssuer issuer, AppLinkService service, AppLinkStore links, AiLinkService aiLink, OidcFormTokens formTokens, HitCounter hits) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            var req = ctx.Request;
            string De(string de, string en) => OidcPages.T(req, de, en);
            // Die Meldung folgt der Sprache der Seite (Accept-Language wie die Seite selbst). Nachdem das Zeichen der Seite verbraucht ist, bekommt jede Ablehnung ein frisches mit:
            // sonst waere der zweite Versuch nach einem Fehler "abgelaufen"
            string? fresh = null; Guid session = Guid.Empty;
            IResult Msg(int status, string de, string? en = null) => Json(new LinkMessage(De(de, en ?? de), fresh is null ? null : fresh), LinkJson.Default.LinkMessage, status);
            IResult Refuse(int status, string de, string en) { if (session != Guid.Empty) fresh = formTokens.Issue(session); return Msg(status, de, en); }
            // wie jede schreibende Anfrage der Seite: Sonderkopfzeile und eigener Origin (der Browser schickt sie nur von JulOS aus; eine fremde Seite kann sie nicht setzen)
            if (req.Headers["X-JulOS"] != "1" || !ApiGuard.SameOrigin(req)) return Msg(403, "Anfrage abgelehnt.", "Request refused.");
            var who = await ApiGuard.ResolveAsync(ctx, auth, rotate: true);
            if (who is null) return Msg(401, "Nicht angemeldet.", "Not signed in.");
            if (!hits.Allow("app-link-confirm:" + who.UserId, 30, Minute)) return Msg(429, "Zu viele Anfragen, bitte kurz warten.", "Too many requests, please wait a moment.");
            if (ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = 16 * 1024;
            LinkConfirmRequest? body;
            try { body = await JsonSerializer.DeserializeAsync(req.Body, LinkJson.Default.LinkConfirmRequest, ctx.RequestAborted); }
            catch (Exception e) when (e is JsonException or BadHttpRequestException) { return Msg(400, "Ungültige Anfrage.", "Invalid request."); }
            if (body is null) return Msg(400, "Ungültige Anfrage.", "Invalid request.");
            if (await oidcApps.OwnerIdAsync(ctx.RequestAborted) != who.UserId) return Msg(403, "Nur der Eigentümer verbindet Apps.", "Only the owner links apps.");
            if (!formTokens.Take(body.FormToken, who.Id)) return Msg(400, "Die Seite ist abgelaufen, bitte neu laden.", "The page has expired, please reload it.");
            session = who.Id;

            // Alles wird noch einmal geprueft: die Felder kommen aus dem Browser, nicht aus der ersten Anfrage der App
            var (r, error) = AppLinkRules.Check(body.App, body.Return, body.Want, body.State, body.CodeChallenge, body.CodeChallengeMethod, body.SigninRedirect, body.SigninPostLogout, body.SigninBackchannelLogout, body.SigninRoles, body.NewKey == true ? "1" : null);
            if (r is null) return Refuse(400, error!, error!);

            var iss = issuer.Value ?? $"{req.Scheme}://{req.Host}";           // die oeffentliche Adresse von JulOS: die App prueft sie gegen den Gewaehrer, zu dem sie die Person geschickt hat (RFC 9207)
            if (body.Action == "deny")
                return Json(new LinkConfirmResponse(OidcRules.WithQuery(r.Return, ("error", "access_denied"), ("state", r.State), ("iss", iss))), LinkJson.Default.LinkConfirmResponse);
            if (body.Action != "link") return Refuse(400, "Ungültige Anfrage.", "Invalid request.");

            // Zuerst alles, was nichts kostet: erst danach wird die Freigabe mit dem zweiten Faktor verbraucht
            if (!links.CanSeal) return Refuse(409, "Ohne Server-Schlüssel kann JulOS keine Schlüssel für die App bereithalten (JULOS_SECRET_KEY setzen).", "Without a server key JulOS cannot hold keys for the app (set JULOS_SECRET_KEY).");
            // Meldungen gehen an Personen mit einer Rolle in der App: ohne die Anmeldung ueber JulOS (Rollen) erreichte die App nie jemanden. Mit dem Haken Meldungen wird die Anmeldung also mit angehakt.
            var wantsNotify = body.Notify == true && r.Want.Contains("notify");
            if (wantsNotify && !r.WantsSignIn) return Refuse(400, "Meldungen brauchen die Anmeldung über JulOS (Rollen): die App muss auch signin mit Adresse verlangen.", "Messages need signing in through JulOS (roles): the app must also ask for signin with an address.");
            var wantsSignIn = (body.SignIn == true || wantsNotify) && r.WantsSignIn;
            if (wantsSignIn && !oidc.Ready) return Refuse(409, "Die Anmeldung über JulOS ist nicht eingerichtet (Einstellungen, Sicherheit, öffentliche Adresse).", "Signing in through JulOS is not set up (Settings, Security, public address).");
            // KI gibt es nur ueber die KI-App (Teil A6): der Haken legt dort den Eintrag der App an, also muss sie verbunden sein
            if (body.Ai == true && !aiLink.Linked) return Refuse(409, "Die KI-App ist nicht verbunden (Einstellungen, KI). Ohne sie gibt es keine KI für Apps.", "The AI app is not linked (Settings, AI). Without it apps get no AI.");
            var wantsTools = body.Tools == true && r.Want.Contains("tools");
            if (body.Ai != true && !wantsSignIn && !wantsTools && !wantsNotify) return Refuse(400, "Mindestens eines wählen: KI, Anmelden, Werkzeuge oder Meldungen.", "Pick at least one: AI, sign-in, tools or messages.");
            var privateNet = false;
            if (wantsSignIn && r.SigninBackchannel is { } back)
            {
                privateNet = body.Private == true;
                if (OidcRules.BackchannelProblem(back, issuer.Value, privateNet) is { } p) return Refuse(400, "signin_backchannel_logout: " + p, "signin_backchannel_logout: " + p);
            }
            long? daily = body.Daily is > 0 ? body.Daily : null, monthly = body.Monthly is > 0 ? body.Monthly : null;
            if (body.Ai == true && AiRules.ValidateBudgets(daily, monthly) is { } limitProblem) return Refuse(400, limitProblem, LimitEnglish(limitProblem));
            // Ein bekannter Ursprung mit anderer Rueckkehr-Adresse: nur mit dem ausdruecklichen Haken (sonst koennte eine Seite derselben Herkunft die Schluessel an einen anderen Pfad umleiten)
            if (await links.FindByOriginAsync(r.Origin, ctx.RequestAborted) is { ReturnUri.Length: > 0 } known && known.ReturnUri != r.Return && body.ReplaceReturn != true)
                return Refuse(409, "Diese App war mit einer anderen Rückkehr-Adresse verbunden. Zum Ersetzen den Haken „Rückkehr-Adresse ersetzen“ setzen.", "This app was linked with a different return address. To replace it, tick “Replace the return address”.");

            // Verbinden braucht jedes Mal einen frischen Code des zweiten Faktors, auch bei ausgeschaltetem Schalter und auch bei einem Zeitfenster: die Freigabe wird hier verbraucht
            if (!await auth.StepUpConsumeAsync(who, ctx.RequestAborted)) return Refuse(403, "Bitte mit dem Code aus der Authenticator-App bestätigen.", "Please confirm with the code from the authenticator app.");

            var hubBase = iss;
            string code;
            try { (code, _) = await service.LinkAsync(r, new LinkChoice(body.Ai == true, wantsSignIn, privateNet, body.Ai == true ? daily : null, body.Ai == true ? monthly : null, wantsTools, who.UserId, wantsNotify), hubBase, issuer.Value, who.UserName, ctx.RequestAborted); }
            catch (InvalidOperationException e) when (e.Message == "name_taken") { return Refuse(409, "Der Name der App ist bei JulOS schon vergeben.", "The name of the app is already taken at JulOS."); }
            // die KI-App hat den Eintrag nicht angelegt: das ganze Verbinden ist zurueckgenommen (nichts bleibt), die Seite sagt warum
            catch (AiRemoteException e) { return Refuse(502, "Verbinden nicht möglich: " + e.Message + " Es wurde nichts verbunden.", "Cannot link: " + e.Message + " Nothing was linked."); }
            return Json(new LinkConfirmResponse(OidcRules.WithQuery(r.Return, ("code", code), ("state", r.State), ("iss", iss))), LinkJson.Default.LinkConfirmResponse);
        });

        // ------------------------------------------------------------------ der Austausch (ohne Sitzung)
        app.MapPost(TokenPath, async (HttpContext ctx, AppLinkStore links, AppLinkService service, AppInstallService install, OidcIssuer issuerUrl, OidcAppStore oidcApps, LinkAuthLimiter limiter, HitCounter hits) =>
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
            await links.SweepAsync(ctx.RequestAborted);
            LinkTokenRequest? body;
            try
            {
                if (ctx.Request.HasFormContentType)      // das Feld keyKeep darf auch als Formularfeld kommen
                {
                    var f = await ctx.Request.ReadFormAsync(ctx.RequestAborted);
                    body = new LinkTokenRequest(f["code"], f["code_verifier"], f["return"], f.TryGetValue("keyKeep", out var kv) ? JsonSerializer.SerializeToElement(kv.ToString()) : null, f["grant"], f["origin"]);
                }
                else body = await JsonSerializer.DeserializeAsync(ctx.Request.Body, LinkJson.Default.LinkTokenRequest, ctx.RequestAborted);
            }
            catch (Exception e) when (e is JsonException or BadHttpRequestException or InvalidDataException) { body = null; }

            async Task<IResult> Fail(string why)
            {
                limiter.Inner.Fail(ip);
                await service.AuditSystem("app.connect.failed", why);       // nie der Code, der Verifier oder ein Schluessel
                return Grant("invalid_grant", "Der Code gilt nicht (mehr).", 400);
            }
            // the install grant (docs/SCOPE-HUB.md "5.2 install link"): {grant:"install", code, origin}, no verifier; the same limiter and the same answer
            if (body is { Grant: not null })
            {
                if (body.Grant != "install" || body is not { Code: { Length: > 0 and <= 200 } icode, Origin: { Length: > 0 and <= 300 } iorigin }) return Grant("invalid_request", "Erwartet {grant: \"install\", code, origin}.", 400);
                var (ok, errCode, status, message) = await install.ExchangeAsync(icode, iorigin, ip, issuerUrl.Value ?? $"{ctx.Request.Scheme}://{ctx.Request.Host}", ctx.RequestAborted);
                return ok is not null ? Json(ok, LinkJson.Default.LinkTokenResponse) : Grant(errCode!, message!, status);
            }
            // eine kaputte oder unvollstaendige Anfrage ist ein Fehler der App, kein Angriff auf den Code: invalid_request, ohne Zaehler der Sperre
            if (body is not { Code: { Length: > 0 and <= 200 } code, CodeVerifier: { Length: > 0 and <= 200 }, Return: { Length: > 0 and <= 300 } }) return Grant("invalid_request", "Erwartet {code, code_verifier, return}.", 400);

            // keyKeep: nur der Wert 1 (Text oder Zahl); alles andere ist ein Fehler der App, der Code bleibt unberuehrt
            var keyKeep = false;
            if (body.KeyKeep is { } kk)
            {
                keyKeep = (kk.ValueKind == JsonValueKind.String && kk.GetString() == "1") || (kk.ValueKind == JsonValueKind.Number && kk.GetRawText() == "1");
                if (!keyKeep) return Grant("invalid_request", "keyKeep: nur der Wert 1 ist erlaubt.", 400);
            }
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
            var bearer = ctx.Request.Headers.Authorization.ToString() is { } h && h.StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) ? h[7..].Trim() : null;
            var current = await links.FindAsync(redeemed.LinkId, ctx.RequestAborted);
            bool madeKey;
            try { (payload, madeKey) = current is null ? (payload, true) : await service.SettleAsync(current, payload, keyKeep, bearer, ctx.RequestAborted); }
            catch (AiRemoteException)
            {
                await links.NoteNoKeyMadeAsync(OidcRules.Hash(code), ctx.RequestAborted);      // nothing was made: a second presentation of this code is invalid, not "reused" (which would revoke a link whose old key was fine)
                return Grant("temporarily_unavailable", "Die KI-App ist nicht erreichbar, bitte noch einmal verbinden.", 502);
            }
            if (!madeKey) await links.NoteNoKeyMadeAsync(OidcRules.Hash(code), ctx.RequestAborted);
            var response = Response(payload, redeemed.HubBase);
            var linked = await links.FindAsync(redeemed.LinkId, ctx.RequestAborted);
            await service.AuditSystem("app.connect.done", linked is null ? null : $"{linked.Name} ({linked.Origin}) schluessel={(madeKey ? "neu" : "behalten")}");
            return Json(response, LinkJson.Default.LinkTokenResponse);
        });

        // ------------------------------------------------------------------ Entkoppeln durch die App
        app.MapDelete(MePath, async (HttpContext ctx, AppKeyGate gw, AppLinkService service) =>
        {
            // der Schluessel der App (gleiche Sperre bei falschen Schluesseln), aber ohne Pruefung des Rechts und auch gesperrt: eine App muss sich immer entkoppeln koennen
            var (caller, fail) = await gw.AuthenticateAsync(ctx, "signin", forUnlink: true);
            if (fail is not null || caller is null) { await AppKeyGate.WriteFail(ctx, fail!); return; }
            await service.UnlinkAsync(caller, ctx.RequestAborted);
            ctx.Response.StatusCode = 204;
        });
    }
}
