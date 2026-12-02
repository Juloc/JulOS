using System.Text;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;

namespace JulOS.Frontend.Link;

internal sealed record AiFail(int Status, string Code, string Message, string? Scope = null, int? RetryAfter = null);

/// <summary>
/// Der Schluessel einer verbundenen App an einem Tor ohne Cookie (Meldungen von Apps, Entkoppeln durch die App): aus "Authorization: Bearer ..." (ein Cookie wird nie gelesen). Die Sperre nach Fehlversuchen
/// gilt vor der Pruefung des Schluessels; auch eine Anfrage ohne Schluessel zaehlt. Das Werkzeug-Tor hat seine eigene Sperre (McpGateway). Die API der Apps fuer die KI gibt es hier nicht mehr (Teil A6): sie lebt in
/// der KI-App (docs/AI-GATEWAY.md). Fehler in der Form {error:{code,message}}.
/// </summary>
internal sealed class AppKeyGate(AiAppStore apps, AiAuthLimiter limiter)
{
    /// <summary>
    /// Schluessel und Recht pruefen. forUnlink: auch ein gesperrter Schluessel und einer ohne das Recht ist gut genug (eine App muss sich immer entkoppeln koennen).
    /// </summary>
    public async Task<(AiApp? App, AiFail? Fail)> AuthenticateAsync(HttpContext ctx, string scope, bool forUnlink = false)
    {
        var client = ctx.Connection.RemoteIpAddress?.ToString() ?? "?";
        if (limiter.Blocked(client)) return (null, new AiFail(429, "rate_limited", "Zu viele ungültige Anfragen, bitte später wieder versuchen.", RetryAfter: 60));
        var key = AiRules.BearerKey(ctx.Request.Headers.Authorization.ToString());
        if (key is null) { limiter.Fail(client); return (null, new AiFail(401, "missing_key", "Authorization: Bearer <Schlüssel> fehlt.")); }
        var app = await apps.FindByKeyAsync(key, ctx.RequestAborted);
        if (app is null) { limiter.Fail(client); return (null, new AiFail(401, "invalid_key", "Der Schlüssel ist ungültig.")); }
        if (!app.Active && !forUnlink) return (null, new AiFail(403, "app_disabled", "Diese App ist gesperrt."));
        if (!forUnlink && !app.Scopes.Contains(scope)) return (null, new AiFail(403, "scope_missing", $"Der Schlüssel dieser App hat das Recht {scope} nicht.", Scope: scope));
        return (app, null);
    }

    public static async Task WriteFail(HttpContext ctx, AiFail fail)
    {
        if (ctx.Response.HasStarted) return;
        ctx.Response.StatusCode = fail.Status;
        if (fail.RetryAfter is { } s) ctx.Response.Headers.RetryAfter = s.ToString();
        ctx.Response.ContentType = "application/json; charset=utf-8";
        await ctx.Response.WriteAsync(JsonSerializer.Serialize(new AiErrorBody(new AiErrorDto(fail.Code, fail.Message, fail.Scope)), AppKeyJson.Default.AiErrorBody), Encoding.UTF8);
    }
}
