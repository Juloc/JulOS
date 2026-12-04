using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Frontend.Link;

namespace JulOS.Frontend.Mcp;

/// <summary>The caller of a key door: the key's app entry, the app link that key belongs to (the AI app's link), and the client the AI app names in the headers.</summary>
internal sealed record ToolCaller(AiApp App, AppLink Link, string ClientId, string ClientName);

/// <summary>A refusal of the key checks: the HTTP status, the stable code and an English text (never a key, never a value).</summary>
internal sealed record DoorFail(int Status, string Code, string Message, int? RetryAfter = null);

/// <summary>
/// The checks that every door for the AI app's key shares (the tool door <c>POST /api/tools/v1</c> and the statement doors <c>/api/tools/v1/statement</c> and below, docs/TOOL-STATEMENTS.md), in this order:
/// 1 the <c>mcp.enabled</c> switch, 2 the limiter for wrong keys (before the key is compared), 3 the key, 4 the key's app is not blocked, 5 the scope the door needs, 6 the key's app link is the AI app's own link (the origin JulOS was linked to the AI app with:
/// before this, any app key with the scope tools could use the door), 7 the client headers (the shapes of <see cref="McpGateway.ClientIdShape"/> and <see cref="McpGateway.CleanClientName"/>).
/// No cookie is ever read.
/// </summary>
internal sealed class ToolKeyAuth(McpSettings settings, AiAppStore apps, AppLinkStore links, AiLinkService aiLink, TimeProvider time)
{
    private readonly AiAuthLimiter _limiter = new(time);

    public async Task<(ToolCaller? Caller, DoorFail? Fail)> AuthenticateAsync(HttpContext ctx, string scope)
    {
        var ct = ctx.RequestAborted;
        if (!settings.Enabled) return (null, new(503, "mcp_disabled", "Access for AI agents is switched off in JulOS."));
        var address = ctx.Connection.RemoteIpAddress?.ToString() ?? "?";
        if (_limiter.Blocked(address)) return (null, new(429, "rate_limited", "Too many invalid requests, try again later.", 60));
        var key = AiRules.BearerKey(ctx.Request.Headers.Authorization.ToString());
        if (key is null) { _limiter.Fail(address); return (null, new(401, "missing_key", "Authorization: Bearer <key> is missing.")); }
        var app = await apps.FindByKeyAsync(key, ct);
        if (app is null) { _limiter.Fail(address); return (null, new(401, "invalid_key", "The key is not valid.")); }
        if (!app.Active) return (null, new(403, "app_blocked", "The key of this app is blocked."));
        if (!app.Scopes.Contains(scope)) return (null, new(403, "scope_missing", $"The key lacks the scope {scope}."));
        // only the AI app's own key: the app link of the key must be the one JulOS was linked to the AI app with
        var link = await links.FindByAiAppAsync(app.Id, ct);
        if (link is null || link.RevokedAt is not null || aiLink.Config() is not { } config || !string.Equals(link.Origin, config.Public, StringComparison.OrdinalIgnoreCase))
            return (null, new(403, "not_ai_app", "This key does not belong to the AI app."));

        var clientId = ctx.Request.Headers[McpGateway.ClientHeader].ToString();
        var clientName = McpGateway.CleanClientName(ctx.Request.Headers[McpGateway.ClientNameHeader].ToString());
        if (!McpGateway.ClientIdShape.IsMatch(clientId)) return (null, new(400, "bad_client", "X-Tool-Client is missing or invalid (1 to 64 characters: A-Z a-z 0-9 _ -)."));
        if (clientName is null) return (null, new(400, "bad_client", "X-Tool-Client-Name is missing or invalid (1 to 60 printable characters)."));
        return (new ToolCaller(app, link, clientId, clientName), null);
    }
}
