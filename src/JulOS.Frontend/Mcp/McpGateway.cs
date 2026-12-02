using System.Text;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using Microsoft.AspNetCore.Http.Features;

namespace JulOS.Frontend.Mcp;

/// <summary>
/// Die Anfrage-Behandlung der Werkzeuge fuer KI-Agenten (docs/MCP.md): MCP-artiges JSON-RPC (tools/list, tools/call), zustandslos, ohne Strom, von Hand geschrieben. Das einzige Tor ist das Werkzeug-Tor
/// <c>POST /api/tools/v1</c> (<see cref="HandleToolsAsync"/>): Zugang NUR mit dem Schluessel einer App mit dem Recht tools, ohne Cookie; <see cref="Auth.ApiGuard"/> laesst genau diesen Pfad durch, das Tor prueft.
/// Reihenfolge: Schalter, Sperre nach falschen Schluesseln (vor der Pruefung des Schluessels), Schluessel, Recht, Client, gesperrt, Ratenlimit, Anfrage. Jeder Aufruf schreibt einen Eintrag in den Verlauf
/// (Zugang, Werkzeug, Host, Ergebniscode; nie ein Inhalt). Das eigene Tor mit eigenen Schluesseln (<c>/api/mcp/v1</c>) gibt es seit Teil A6 nicht mehr: die Agenten gehen zur KI-App.
/// </summary>
internal sealed partial class McpGateway(McpSettings settings, McpClientStore clients, AiAppStore apps, McpAuditStore audit, McpTools tools, McpTerminalTools terminals, HitCounter hits, TimeProvider time, ILogger<McpGateway> log)
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    /// <summary>Alle Werkzeuge: die Lese-Werkzeuge der Hosts und die des geteilten Terminals.</summary>
    public static IEnumerable<McpToolDef> AllTools => McpTools.Defs.Concat(McpTerminalTools.Defs);

    // ---------------------------------------------------------------- Antworten

    private static async Task Write(HttpContext ctx, int status, Action<Utf8JsonWriter> body)
    {
        if (ctx.Response.HasStarted) return;
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) { w.WriteStartObject(); w.WriteString("jsonrpc", "2.0"); body(w); w.WriteEndObject(); }
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-store";
        await ctx.Response.Body.WriteAsync(ms.ToArray(), ctx.RequestAborted);
    }

    private static void WriteId(Utf8JsonWriter w, JsonElement? id)
    {
        w.WritePropertyName("id");
        if (id is { } i) i.WriteTo(w); else w.WriteNullValue();
    }

    /// <summary>Fehler als JSON-RPC-Objekt; <c>data.code</c> ist der Code fuer Programme (missing_key, invalid_key, ...), message der Text fuer Menschen.</summary>
    private static Task Error(HttpContext ctx, int status, JsonElement? id, int rpcCode, string code, string message, int? retryAfter = null)
    {
        // Werkzeug-Tor: nur Ablehnungen der Leitung tragen einen anderen Status (401, 403 scope_missing und app_blocked, 429, 503); alles andere ist eine JSON-RPC-Antwort mit Status 200
        if (ctx.Items.ContainsKey(ToolDoorFlag) && status is not (401 or 429 or 503) && !(status == 403 && code is "scope_missing" or "app_blocked")) status = 200;
        if (retryAfter is { } s) ctx.Response.Headers.RetryAfter = s.ToString();
        return Write(ctx, status, w =>
        {
            WriteId(w, id);
            w.WriteStartObject("error");
            w.WriteNumber("code", rpcCode); w.WriteString("message", message);
            w.WriteStartObject("data"); w.WriteString("code", code); w.WriteEndObject();
            w.WriteEndObject();
        });
    }

    /// <summary>Schreibt den Eintrag in den Verlauf; false, wenn das nicht ging. Wo keine Daten eines Hosts folgen, darf der Aufruf trotzdem weitergehen (initialize, tools/list, Ablehnungen).</summary>
    private async Task<bool> Audit(McpClient c, string tool, string? host, string result)
    {
        try { await audit.AddAsync(c.UserId, c.Name, tool, host, result, CancellationToken.None); return true; }
        catch (Exception e) when (e is Npgsql.NpgsqlException or InvalidOperationException) { log.LogError(e, "MCP: Verlauf konnte nicht geschrieben werden"); return false; }
    }

    // ---------------------------------------------------------------- Anfrage

    /// <summary>
    /// Alles ab dem bekannten Zugang: Bremsen, gesperrt, abgelaufen, Anfrage lesen, Methode. Nur tools/list und tools/call (nichts anderes gibt es am Werkzeug-Tor).
    /// </summary>
    private async Task ServeAsync(HttpContext ctx, McpClient client)
    {
        var ct = ctx.RequestAborted;
        // Grobe Bremse vor allem anderen (beide Grenzen zusammen); die feine je Art folgt, sobald klar ist, was gefragt wird
        if (!hits.Allow("mcp-rate-all:" + client.Id, McpRules.RatePerMinute + McpRules.TerminalRatePerMinute, Minute)) { await Error(ctx, 429, null, -32000, "rate_limited", "Zu viele Anfragen pro Minute.", 15); return; }
        if (!client.Active) { await Audit(client, "-", null, "client_blocked"); await Error(ctx, 403, null, -32001, "client_blocked", "Dieser Zugang ist gesperrt."); return; }

        JsonDocument doc;
        if (ctx.Request.ContentLength is { } len && len > McpRules.MaxBody) { await Error(ctx, 413, null, -32600, "request_too_large", "Die Anfrage ist zu groß."); return; }
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = McpRules.MaxBody;
        try { doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ct); }
        catch (JsonException) { await Error(ctx, 400, null, -32700, "parse_error", "Der Körper ist kein gültiges JSON."); return; }
        catch (BadHttpRequestException) { await Error(ctx, 413, null, -32600, "request_too_large", "Die Anfrage ist zu groß."); return; }

        using (doc)
        {
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("method", out var m) || m.ValueKind != JsonValueKind.String)
            { await Error(ctx, 400, null, -32600, "invalid_request", "Erwartet wird ein JSON-RPC-Aufruf mit method (Listen von Aufrufen gibt es nicht)."); return; }
            JsonElement? id = root.TryGetProperty("id", out var idEl) && idEl.ValueKind is JsonValueKind.String or JsonValueKind.Number ? idEl : null;
            var isNotification = !root.TryGetProperty("id", out _);
            var method = m.GetString()!;

            // Terminal-Werkzeuge haben ihre eigene Grenze (120 je Minute), alles andere die von Stufe 1 (60 je Minute); Aufrufe ueber der Grenze stehen nicht im Verlauf
            var terminal = method == "tools/call" && McpTerminalTools.Is(ToolName(root));
            var (bucket, perMinute) = terminal ? ("mcp-term-rate:", McpRules.TerminalRatePerMinute) : ("mcp-rate:", McpRules.RatePerMinute);
            if (!hits.Allow(bucket + client.Id, perMinute, Minute)) { await Error(ctx, 429, id, -32000, "rate_limited", $"Mehr als {perMinute} Anfragen pro Minute.", 15); return; }

            await clients.TouchAsync(client.Id, CancellationToken.None);
            // Meldungen ohne id (zum Beispiel notifications/initialized) bekommen keine Antwort ausser "angenommen"
            if (isNotification) { ctx.Response.StatusCode = 202; return; }

            switch (method)
            {
                case "tools/list":
                    await Audit(client, "tools/list", null, "ok");
                    await Write(ctx, 200, w =>
                    {
                        WriteId(w, id);
                        w.WriteStartObject("result"); w.WriteStartArray("tools");
                        foreach (var t in AllTools)
                        {
                            w.WriteStartObject();
                            w.WriteString("name", t.Name); w.WriteString("title", t.Title); w.WriteString("description", t.Description);
                            w.WritePropertyName("inputSchema"); w.WriteRawValue(t.SchemaJson);
                            w.WriteStartObject("annotations"); w.WriteBoolean("readOnlyHint", t.ReadOnly); w.WriteBoolean("destructiveHint", !t.ReadOnly); w.WriteBoolean("openWorldHint", false); w.WriteEndObject();
                            w.WriteEndObject();
                        }
                        w.WriteEndArray(); w.WriteEndObject();
                    });
                    return;
                case "tools/call":
                    await CallTool(ctx, client, id, root, ct);
                    return;
                default:
                    await Error(ctx, 200, id, -32601, "method_not_found", "Diese Methode gibt es nicht (tools/list, tools/call).");
                    return;
            }
        }
    }

    private static string? ToolName(JsonElement root) =>
        root.TryGetProperty("params", out var p) && p.ValueKind == JsonValueKind.Object && p.TryGetProperty("name", out var n) && n.ValueKind == JsonValueKind.String ? n.GetString() : null;

    private async Task CallTool(HttpContext ctx, McpClient client, JsonElement? id, JsonElement root, CancellationToken ct)
    {
        var p = root.TryGetProperty("params", out var pe) && pe.ValueKind == JsonValueKind.Object ? pe : default;
        var name = ToolName(root);
        var terminal = McpTerminalTools.Is(name);
        if (!McpTools.Known(name) && !terminal)
        {
            await Audit(client, "unknown", null, "unknown_tool");       // nie der Name aus dem Aufruf
            await Error(ctx, 200, id, -32602, "unknown_tool", "Dieses Werkzeug gibt es nicht (siehe tools/list).");
            return;
        }
        var args = p.TryGetProperty("arguments", out var a) ? a : default;
        McpOutcome outcome;
        try { outcome = terminal ? await terminals.CallAsync(client, name!, args, (code, host) => Audit(client, name!, host, code), ct) : await tools.CallAsync(client, name!, args, ct); }
        catch (Exception e) when (e is not OperationCanceledException)
        {
            // Im Log nur Zugang, Werkzeug und Art des Fehlers, nie ein Inhalt
            log.LogWarning("MCP: {Client} {Tool} fehlgeschlagen ({Type})", client.Name, name, e.GetType().Name);
            outcome = new McpOutcome("internal_error", null, """{"error":"internal_error"}""", true);
        }
        // Ohne Eintrag im Verlauf verlassen keine Daten das Tor (wie bei den Aktionen auf Hosts: ohne Eintrag keine Aktion)
        if (!outcome.Audited && !await Audit(client, name!, outcome.Host, outcome.Code)) outcome = new McpOutcome("internal_error", null, """{"error":"internal_error"}""", true);
        await Write(ctx, 200, w =>
        {
            WriteId(w, id);
            w.WriteStartObject("result");
            w.WriteStartArray("content"); w.WriteStartObject(); w.WriteString("type", "text"); w.WriteString("text", outcome.Text); w.WriteEndObject(); w.WriteEndArray();
            w.WriteBoolean("isError", outcome.IsError);
            w.WriteEndObject();
        });
    }
}
