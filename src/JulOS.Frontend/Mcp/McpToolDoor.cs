using System.Text.RegularExpressions;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;

namespace JulOS.Frontend.Mcp;

/// <summary>
/// Das Werkzeug-Tor (docs/MCP.md, Teil A5 von docs/AI-APP-PLAN.md): <c>POST /api/tools/v1</c>, nur <c>tools/list</c> und <c>tools/call</c>. Hier ruft die KI-App (ai) die Werkzeuge von JulOS fuer
/// die KI-Clients, die dort ihre eigenen Schluessel haben (das eigene Tor von JulOS mit eigenen Schluesseln gibt es seit Teil A6 nicht mehr). Der Aufruf traegt den Schluessel der App (das Recht tools) und nennt den Client in <c>X-Tool-Client</c> (Kennung) und <c>X-Tool-Client-Name</c>.
/// Jeder dieser Clients ist bei JulOS ein Zugang "ueber die KI-App" ohne eigenen Schluessel und mit Stufe none auf jedem Host, bis der Besitzer sie hebt: Stufen, Teilen, Grenzen, Kappen und Verlauf
/// sind genau die des eigenen Tors (dieselbe Anfrage-Behandlung, <see cref="ServeAsync"/>). Ein gesperrter App-Schluessel sperrt alle seine Clients.
/// </summary>
internal sealed partial class McpGateway
{
    public const string ToolsPath = "/api/tools/v1";
    public const string ClientHeader = "X-Tool-Client", ClientNameHeader = "X-Tool-Client-Name";
    public const string ViaPrefix = "über die KI-App: ";
    private static readonly Regex ClientIdShape = new("^[A-Za-z0-9_-]{1,64}$", RegexOptions.Compiled);
    // Eigene Bremse fuer falsche Schluessel (20 je Minute und Adresse)
    private readonly AiAuthLimiter _toolsLimiter = new(time);

    private const string ToolDoorFlag = "mcp.tool-door";

    public static bool IsToolsPath(PathString path) => path.Equals(ToolsPath);

    /// <summary>Name des Clients aus dem Kopf (URL-kodiert, damit er auch Umlaute tragen kann): dekodiert 1 bis 60 druckbare Zeichen (keine Steuerzeichen); sonst null.</summary>
    internal static string? CleanClientName(string? raw)
    {
        string? decoded;
        try { decoded = raw is null ? null : Uri.UnescapeDataString(raw); } catch (UriFormatException) { return null; }
        var n = decoded?.Trim();
        return n is { Length: >= 1 and <= 60 } && !n.Any(char.IsControl) ? n : null;
    }

    public async Task HandleToolsAsync(HttpContext ctx)
    {
        var ct = ctx.RequestAborted;
        ctx.Items[ToolDoorFlag] = true;
        if (!settings.Enabled) { await Error(ctx, 503, null, -32000, "mcp_disabled", "Der Zugang für KI-Agenten ist in JulOS ausgeschaltet."); return; }
        var address = ctx.Connection.RemoteIpAddress?.ToString() ?? "?";
        if (_toolsLimiter.Blocked(address)) { await Error(ctx, 429, null, -32000, "rate_limited", "Zu viele ungültige Anfragen, bitte später wieder versuchen.", 60); return; }
        var key = AiRules.BearerKey(ctx.Request.Headers.Authorization.ToString());
        if (key is null) { _toolsLimiter.Fail(address); await Error(ctx, 401, null, -32001, "missing_key", "Authorization: Bearer <Schlüssel> fehlt."); return; }
        var app = await apps.FindByKeyAsync(key, ct);
        if (app is null) { _toolsLimiter.Fail(address); await Error(ctx, 401, null, -32001, "invalid_key", "Der Schlüssel ist ungültig."); return; }
        if (!app.Active) { await Error(ctx, 403, null, -32001, "app_blocked", "Der Schlüssel dieser App ist gesperrt."); return; }
        if (!app.Scopes.Contains("tools")) { await Error(ctx, 403, null, -32001, "scope_missing", "Dem Schlüssel fehlt das Recht tools."); return; }

        var clientId = ctx.Request.Headers[ClientHeader].ToString();
        var clientName = CleanClientName(ctx.Request.Headers[ClientNameHeader].ToString());
        if (!ClientIdShape.IsMatch(clientId)) { await Error(ctx, 400, null, -32600, "bad_client", "X-Tool-Client fehlt oder ist ungültig (1 bis 64 Zeichen: A-Z a-z 0-9 _ -)."); return; }
        if (clientName is null) { await Error(ctx, 400, null, -32600, "bad_client", "X-Tool-Client-Name fehlt oder ist ungültig (1 bis 60 druckbare Zeichen)."); return; }
        if (await apps.OwnerOfAsync(app.Id, ct) is not { } owner) { await Error(ctx, 403, null, -32001, "no_owner", "Dem Schlüssel ist kein Besitzer zugeordnet."); return; }

        var client = await clients.FindViaAsync(app.Id, clientId, ct);
        if (client is null)
        {
            // Der erste Aufruf eines neuen Clients legt seinen Zugang an: Stufe none auf jedem Host, bis der Besitzer sie hebt
            if ((await clients.ListAsync(ct)).Count(c => c.UserId == owner) >= McpEndpoints.MaxClients) { await Error(ctx, 409, null, -32000, "too_many", "Zu viele Zugänge."); return; }
            client = await clients.CreateViaAsync(owner, app.Id, clientId, ViaPrefix + clientName, ct);
            log.LogInformation("MCP: neuer Zugang über die KI-App ({Name})", client.Name);
        }
        await ServeAsync(ctx, client);
    }
}
