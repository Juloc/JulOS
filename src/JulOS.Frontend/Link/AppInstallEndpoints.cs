using System.Security.Cryptography;
using System.Text.Json;
using System.Text.Json.Serialization;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Backend.Services;
using JulOS.Frontend.Auth;

namespace JulOS.Frontend.Link;

/// <summary>What the Docker app sends to ask for an install code (the catalog entry's wishes). Same names as the connect page's query.</summary>
internal sealed record InstallCodeRequest(
    string? Name, string? Origin, string? Want,
    [property: JsonPropertyName("signin_redirect")] string? SigninRedirect, [property: JsonPropertyName("signin_post_logout")] string? SigninPostLogout,
    [property: JsonPropertyName("signin_backchannel_logout")] string? SigninBackchannelLogout, [property: JsonPropertyName("signin_roles")] string? SigninRoles,
    [property: JsonPropertyName("private_network")] bool? PrivateNetwork = null, bool? Replace = null);
internal sealed record InstallCodeResponse(string Code, DateTimeOffset ExpiresAt);

[JsonSourceGenerationOptions(PropertyNamingPolicy = JsonKnownNamingPolicy.CamelCase, DefaultIgnoreCondition = JsonIgnoreCondition.WhenWritingNull)]
[JsonSerializable(typeof(InstallCodeRequest))]
[JsonSerializable(typeof(InstallCodeResponse))]
[JsonSerializable(typeof(InstallGrant))]
internal sealed partial class InstallJson : JsonSerializerContext;

/// <summary>
/// The granting side of the install link (docs/SCOPE-HUB.md "5.2 install link"): the Docker app asks for a one-time code with its key (scope apps.install), the new app exchanges it at its first start for its
/// key and scopes. Reuses <see cref="AppLinkService.LinkAsync"/>, so an install makes the same entries as a connect (key, sign-in client with roles, AI entry, tools owner), always with a fresh key.
/// A code or a key is never logged or audited.
/// </summary>
internal sealed class AppInstallService(AppInstallStore installs, AppLinkService link, AppLinkStore links, OidcAppStore oidcApps, OidcService oidc, OidcIssuer issuer, AiLinkService aiLink, LinkAuthLimiter limiter, SecurityAuditStore audit, TimeProvider clock)
{
    public enum Fail { None, BadRequest, Conflict, Unavailable }

    /// <summary>The address of JulOS itself or of the AI app: an install can never take these over (the AI app's link carries the scope statements).</summary>
    private bool OwnOrigin(string origin) => aiLink.IsAiApp(origin) || (AppLinkRules.OriginOf(issuer.Value) is { } own && string.Equals(own, origin, StringComparison.OrdinalIgnoreCase));

    /// <summary>An existing live link is replaced only when replace is said AND the last install of it came from the same issuing app; any other link needs the owner's page.</summary>
    private async Task<bool> MayReplaceAsync(AppLink existing, bool replace, Guid issuedBy, CancellationToken ct) => replace && await links.InstalledByAsync(existing.Id, ct) == issuedBy;

    /// <summary>Checks the wishes, cuts them to what JulOS offers and stores a code. Error: a text for the caller, never a partial code.</summary>
    public async Task<(InstallCodeResponse? Ok, Fail Fail, string? Message)> IssueAsync(AiApp caller, InstallCodeRequest body, CancellationToken ct)
    {
        if (!links.CanSeal) return (null, Fail.Conflict, "Without a server key JulOS cannot hold keys for the app (set JULOS_SECRET_KEY).");
        if (body.PrivateNetwork is not null || !string.IsNullOrEmpty(body.SigninBackchannelLogout)) return (null, Fail.BadRequest, "private_network and signin_backchannel_logout cannot be set at install; the owner sets them afterwards.");
        if (body.Origin is null || AppLinkRules.OriginOf(body.Origin) is not { } origin || !string.Equals(body.Origin.TrimEnd('/'), origin, StringComparison.OrdinalIgnoreCase)) return (null, Fail.BadRequest, "origin: an origin only (https://host[:port]).");
        // the checks of the connect page, with a made-up return address, state and challenge (nothing of them is used later)
        var verifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var (r, error) = AppLinkRules.Check(body.Name, origin + "/connect/back", body.Want, verifier, OidcRules.S256(verifier), "S256", body.SigninRedirect, body.SigninPostLogout, body.SigninBackchannelLogout, body.SigninRoles);
        if (r is null) return (null, Fail.BadRequest, error);
        if (OwnOrigin(origin)) return (null, Fail.BadRequest, "origin: this address belongs to JulOS or the AI app and cannot be installed.");
        var want = AppInstallRules.Cap(r.Want);
        if (want.Length == 0) return (null, Fail.BadRequest, "want: at least one of ai, signin, tools, notify.");
        var signIn = want.Contains("signin") && r.WantsSignIn;
        if (want.Contains("signin") && !r.WantsSignIn) return (null, Fail.BadRequest, "signin needs signin_redirect and signin_roles.");
        if (signIn && !oidc.Ready) return (null, Fail.Conflict, "Signing in through JulOS is not set up.");
        if (want.Contains("notify") && !signIn) return (null, Fail.BadRequest, "notify needs signin.");
        if (want.Contains("ai") && !aiLink.Linked) return (null, Fail.Conflict, "The AI app is not linked.");
        if (await oidcApps.OwnerIdAsync(ct) is null) return (null, Fail.Conflict, "JulOS has no owner yet.");
        // an app that is linked already is not taken over by accident: replace has to be said
        if (await links.FindByOriginAsync(origin, ct) is { RevokedAt: null } existing && !await MayReplaceAsync(existing, body.Replace == true, caller.Id, ct)) return (null, Fail.Conflict, "already_linked");

        var grant = new InstallGrant(r.Name, origin, r.Return, want, signIn ? r.SigninRedirect : null, signIn ? r.SigninPostLogout : null, null, signIn ? r.SigninRoles : null, false, body.Replace == true);
        var code = AppInstallRules.NewCode();
        await installs.IssueAsync(OidcRules.Hash(code), origin, JsonSerializer.Serialize(grant, InstallJson.Default.InstallGrant), caller.Id, ct);
        await Audit("app.install.issue", $"{r.Name} ({origin}) scopes={string.Join(",", want)} von {caller.Name}");
        return (new InstallCodeResponse(code, clock.GetUtcNow() + AppInstallRules.CodeLifetime), Fail.None, null);
    }

    /// <summary>
    /// The exchange (grant "install"): the code, bound to the origin, is used up at once. Answers like the connect exchange, or null with an error code and status. Wrong tries count against the address like wrong connect codes.
    /// </summary>
    public async Task<(LinkTokenResponse? Ok, string? Code, int Status, string? Message)> ExchangeAsync(string code, string origin, string ip, string hubBase, CancellationToken ct)
    {
        async Task<(LinkTokenResponse?, string?, int, string?)> Invalid(string why)
        {
            limiter.Inner.Fail(ip);
            await link.AuditSystem("app.connect.failed", why);
            return (null, "invalid_grant", 400, "Der Code gilt nicht (mehr).");
        }
        if (!AppInstallRules.CodeShape(code)) return await Invalid("Install-Code: falsche Form");
        var hash = OidcRules.Hash(code);
        var normalized = AppLinkRules.OriginOf(origin);
        if (normalized is null) return (null, "invalid_request", 400, "origin fehlt oder ist keine Adresse.");
        var (result, json, linkId, issuedBy) = await installs.RedeemAsync(hash, normalized, ct);
        if (result == InstallRedeem.Reused)
        {
            if (linkId is { } id && await links.FindAsync(id, ct) is { } used) { await link.RevokeAsync(used, "code_reused", ct); return await Invalid($"Install-Code wiederverwendet, widerrufen: {used.Name}"); }
            return await Invalid("Install-Code wiederverwendet");
        }
        if (result != InstallRedeem.Ok || json is null || issuedBy is not { } issuer0) return await Invalid("Install-Code, Adresse stimmt nicht oder abgelaufen");

        var grant = JsonSerializer.Deserialize(json, InstallJson.Default.InstallGrant)!;
        // the checks of the issue are made again: the world may have changed in the 30 minutes
        if (OwnOrigin(grant.Origin)) return await Invalid("Install-Code fuer eine eigene Adresse");
        if (await links.FindByOriginAsync(grant.Origin, ct) is { RevokedAt: null } existing && !await MayReplaceAsync(existing, grant.Replace, issuer0, ct)) return (null, "already_linked", 409, "Die App ist inzwischen verbunden.");
        var owner = await oidcApps.OwnerIdAsync(ct);
        if (owner is not { } ownerId) return (null, "temporarily_unavailable", 409, "JulOS hat keinen Eigentümer.");
        // the connect machinery with a verifier of its own: nothing leaves JulOS, the code made here is redeemed on the spot
        var verifier = Convert.ToBase64String(RandomNumberGenerator.GetBytes(32)).TrimEnd('=').Replace('+', '-').Replace('/', '_');
        var req = new AppLinkRequest(grant.Name, grant.Return, grant.Origin, verifier, OidcRules.S256(verifier), grant.Want, grant.SigninRedirect, grant.SigninPostLogout, grant.SigninBackchannel, grant.SigninRoles, NewKey: true);
        var choice = new LinkChoice(grant.Want.Contains("ai") && aiLink.Linked, grant.Want.Contains("signin") && grant.SigninRedirect is not null, grant.PrivateNetwork,
            AppLinkService.DefaultDaily, AppLinkService.DefaultMonthly, grant.Want.Contains("tools"), ownerId, grant.Want.Contains("notify"));
        string connectCode;
        try { (connectCode, _) = await link.LinkAsync(req, choice, hubBase, issuer.Value, "install", ct); }
        catch (InvalidOperationException e) when (e.Message == "name_taken") { return (null, "name_taken", 409, "Der Name der App ist bei JulOS schon vergeben."); }
        catch (AiRemoteException) { return (null, "temporarily_unavailable", 502, "Die KI-App ist nicht erreichbar, bitte einen neuen Code holen."); }
        var (rr, redeemed, _) = await links.RedeemAsync(OidcRules.Hash(connectCode), verifier, grant.Return, ct);
        // what LinkAsync made must not stay when the app never gets its key
        async Task<(LinkTokenResponse?, string?, int, string?)> Undo()
        {
            if (await links.FindByOriginAsync(grant.Origin, CancellationToken.None) is { } made) await link.RevokeAsync(made, "install_failed", CancellationToken.None);
            return (null, "server_error", 500, "Verbinden fehlgeschlagen, bitte einen neuen Code holen.");
        }
        if (rr != AppLinkRedeem.Ok || redeemed is null) return await Undo();
        var payload = JsonSerializer.Deserialize(redeemed.PayloadJson, LinkJson.Default.LinkPayload)!;
        if (payload.Scopes.Contains("statements") || payload.Scopes.Contains(AppInstallRules.IssueScope)) return await Undo();      // an install never holds these
        var made = await links.FindAsync(redeemed.LinkId, ct);
        await installs.SetLinkAsync(hash, redeemed.LinkId, made?.Generation ?? 1, ct);
        await links.SetInstalledByAsync(redeemed.LinkId, issuer0, ct);
        var response = AppLinkEndpoints.Response(payload, redeemed.HubBase);
        await link.AuditSystem("app.connect.done", $"{grant.Name} ({grant.Origin}) schluessel=neu (Installation)");
        return (response, null, 200, null);
    }

    private async Task Audit(string evt, string detail)
    {
        try { await audit.AddAsync("app-install", evt, detail, CancellationToken.None); } catch (Exception) { /* the audit must not break an install; the log of the host has the call */ }
    }
}

internal static class AppInstallEndpoints
{
    public const string IssuePath = "/api/apps/install-code";
    public static bool IsPath(PathString path, string method) => path.Equals(IssuePath) && HttpMethods.IsPost(method);

    public static void MapAppInstall(this IEndpointRouteBuilder app)
    {
        app.MapPost(IssuePath, async (HttpContext ctx, AppKeyGate gate, AppInstallService service, HitCounter hits) =>
        {
            ctx.Response.Headers.CacheControl = "no-store";
            var (caller, fail) = await gate.AuthenticateAsync(ctx, AppInstallRules.IssueScope);
            if (fail is not null || caller is null) { await AppKeyGate.WriteFail(ctx, fail!); return Results.Empty; }
            if (!hits.Allow("app-install-issue:" + caller.Id, 20, TimeSpan.FromMinutes(1))) { ctx.Response.Headers.RetryAfter = "60"; return Err("rate_limited", "Too many requests.", 429); }
            if (ctx.Features.Get<Microsoft.AspNetCore.Http.Features.IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = 8 * 1024;
            InstallCodeRequest? body;
            try { body = await JsonSerializer.DeserializeAsync(ctx.Request.Body, InstallJson.Default.InstallCodeRequest, ctx.RequestAborted); }
            catch (Exception e) when (e is JsonException or BadHttpRequestException) { body = null; }
            if (body is null) return Err("invalid_request", "Expected a JSON body.", 400);
            var (ok, f, message) = await service.IssueAsync(caller, body, ctx.RequestAborted);
            if (ok is not null) return Results.Text(JsonSerializer.Serialize(ok, InstallJson.Default.InstallCodeResponse), "application/json; charset=utf-8", System.Text.Encoding.UTF8, 200);
            return f == AppInstallService.Fail.Conflict ? Err(message == "already_linked" ? "already_linked" : "unavailable", message == "already_linked" ? "This origin is linked already; say replace to install over it." : message!, 409) : Err("invalid_request", message!, 400);
        });
    }

    private static IResult Err(string code, string text, int status) => Results.Text(JsonSerializer.Serialize(new AiErrorBody(new AiErrorDto(code, text)), AppKeyJson.Default.AiErrorBody), "application/json; charset=utf-8", System.Text.Encoding.UTF8, status);
}
