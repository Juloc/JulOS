using System.Text;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Frontend.Ai;
using JulOS.Frontend.Auth;
using JulOS.Integrations;
using JulOS.Integrations.Ssh;

namespace JulOS.Frontend.Mcp;

/// <summary>
/// Zugang fuer KI-Agenten (docs/MCP.md). Zwei getrennte Teile:
/// 1. <c>POST /api/mcp/v1</c> fuer die Agenten: Zugang NUR mit dem Schluessel des Zugangs, ohne Cookie (das Tor <see cref="McpGateway"/> prueft; <see cref="ApiGuard"/> laesst genau diesen Pfad durch).
/// 2. <c>/api/mcp/*</c> fuer die Einstellungen: wie alles andere hinter ApiGuard (Sitzung, Origin); jede Aenderung verlangt die frische Freigabe mit dem zweiten Faktor (StepUpPolicy) und steht im Sicherheitsverlauf.
/// </summary>
internal static class McpEndpoints
{
    public const int MaxClients = 50;
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private static IResult Error(int status, string message, string code = "invalid") =>
        Results.Text(JsonSerializer.Serialize(new ErrorBody(message, Code: code), McpJson.Default.ErrorBody), "application/json", Encoding.UTF8, status);

    public static IServiceCollection AddMcp(this IServiceCollection services)
    {
        // Der Server laeuft ohne Reflection-JSON: die Anfragen der Einstellungen werden mit dem eigenen Kontext gelesen
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Add(McpJson.Default));
        services.AddSingleton<McpClientStore>();
        services.AddSingleton<McpAuditStore>();
        services.AddSingleton<McpSettings>();
        services.AddSingleton<McpTools>();
        services.AddSingleton<TerminalShares>();
        services.AddSingleton<McpTerminalTools>();
        services.AddHostedService<TerminalShareSweeper>();
        services.AddSingleton(_ => AppInfo.From(typeof(Program).Assembly, Environment.GetEnvironmentVariable("JULOS_BUILD_DATE")));
        services.AddSingleton<McpGateway>();
        return services;
    }

    public static void MapMcp(this IEndpointRouteBuilder app)
    {
        app.MapPost(McpGateway.Path, (HttpContext ctx, McpGateway gw) => gw.HandleAsync(ctx));
        app.MapPost(McpGateway.ToolsPath, (HttpContext ctx, McpGateway gw) => gw.HandleToolsAsync(ctx));
        MapAdmin(app);
    }

    /// <summary>
    /// Ein offenes Terminal mit einem Zugang teilen (docs/MCP-TERMINAL.md). Hinter der Sitzung; das Teilen verlangt immer den zweiten Faktor (<see cref="StepUpPolicy.Always"/>), das Beenden nie:
    /// beenden muss sofort gehen. Geteilt wird nur ein Terminal, das in diesem Moment offen ist und dem Benutzer gehoert, mit einem eigenen, aktiven Zugang, der den Host des Terminals lesen darf.
    /// </summary>
    private static void MapTerminalShares(IEndpointRouteBuilder app, Func<HttpContext, SessionIdentity> who, Func<HttpContext, HitCounter, bool> limited, Func<IResult> tooMany,
        Func<HttpContext, McpClientStore, Guid, Task<McpClient?>> mine)
    {
        app.MapPost("/api/mcp/terminals", async (TerminalShareRequest body, HttpContext ctx, McpSettings settings, McpClientStore clients, ConnectionStore connections, HostStore hosts,
            LiveTerminals live, TerminalShares shares, TimeProvider time, HitCounter hits) =>
        {
            if (limited(ctx, hits)) return tooMany();
            if (!settings.Enabled) return Error(409, "Der Zugang für KI-Agenten ist ausgeschaltet.", "mcp_disabled");
            if (body.Connection is not { } connectionId || body.Client is not { } clientId) return Error(400, "Terminal oder Zugang fehlt.");
            var minutes = body.Minutes ?? TerminalShares.DefaultMinutes;
            if (minutes is < 1 or > TerminalShares.MaxMinutes) return Error(400, "Die Zeit liegt zwischen einer Minute und acht Stunden.", "bad_minutes");
            var me = who(ctx);
            var c = await connections.GetAsync(me.UserId, connectionId, ctx.RequestAborted);
            if (c is null || c.Kind != "terminal") return Error(404, "Dieses Terminal gibt es nicht.", "not_found");
            if (await mine(ctx, clients, clientId) is not { } client) return Error(404, "Zugang nicht gefunden.", "not_found");
            if (!client.Active || client.IsExpired(time.GetUtcNow())) return Error(409, "Dieser Zugang ist gesperrt oder abgelaufen.", "client_inactive");
            var host = (await hosts.ListAsync(me.UserId, ctx.RequestAborted)).FirstOrDefault(h => h.Id == c.HostId);
            if (host is null || !client.CanRead(host.Id)) return Error(403, "Dieser Zugang darf den Host des Terminals nicht lesen.", "no_access");
            var terminal = live.Find(me.UserId, SessionRegistry.SlotOf(me.UserId, connectionId, body.Sid));
            if (terminal is null) return Error(404, "Dieses Terminal ist nicht offen.", "not_open");
            if (shares.CountFor(me.UserId) >= TerminalShares.MaxPerUser) return Error(409, "Es sind schon vier Terminals geteilt.", "too_many");      // TerminalShares.MaxPerUser
            var share = await shares.StartAsync(me.UserId, me.UserName, me.Id, client, host.Id, host.Name, terminal, minutes);
            if (share is null) return Error(409, "Dieses Terminal ist schon geteilt.", "already_shared");
            return Results.Json(new TerminalShareDto(share.Id, share.ClientName, share.Until), McpJson.Default.TerminalShareDto, statusCode: 201);
        });

        // Beenden: immer 204, auch fuer ein unbekanntes oder fremdes Teilen (nichts verraet, ob es das gibt)
        app.MapDelete("/api/mcp/terminals/{id}", async (string id, HttpContext ctx, TerminalShares shares) =>
        {
            var me = who(ctx).UserId;
            foreach (var s in shares.All.Where(s => s.Id == id && s.UserId == me).ToList()) await shares.EndAsync(s, "owner");
            return Results.NoContent();
        });
    }

    private static void MapAdmin(IEndpointRouteBuilder app)
    {
        var log = app.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Mcp");
        SessionIdentity Who(HttpContext ctx) => (SessionIdentity)ctx.Items[ApiGuard.IdentityKey]!;

        async Task Audit(SecurityAuditStore audit, HttpContext ctx, string evt, string? detail = null)
        {
            log.LogWarning("MCP: {Event} von {User}{Detail}", evt, Who(ctx).UserName, detail is null ? "" : ": " + detail);
            try { await audit.AddAsync(Who(ctx).UserName, evt, detail, CancellationToken.None); }
            catch (Exception e) { log.LogError(e, "Verlauf des Zugangs fuer KI-Agenten konnte nicht geschrieben werden"); }
        }

        bool Limited(HttpContext ctx, HitCounter hits) => !hits.Allow("mcp-write:" + Who(ctx).UserId, 30, Minute);
        IResult TooMany() => Error(429, "Zu viele Anfragen, bitte kurz warten.", "rate_limited");

        McpClientDto ToDto(McpClient c, Dictionary<Guid, string> names, TimeProvider time) =>
            new(c.Id, c.Name, c.KeyHint, c.Active, c.ExpiresAt, c.IsExpired(time.GetUtcNow()), c.CreatedAt, c.LastUsedAt,
                [.. c.Hosts.Where(h => names.ContainsKey(h.Key)).OrderBy(h => names[h.Key], StringComparer.OrdinalIgnoreCase).Select(h => new McpClientHostDto(h.Key, names[h.Key], h.Value))], c.IsVia);

        // Zugaenge eines anderen Benutzers sind hier nicht zu sehen und nicht zu aendern
        async Task<McpClient?> Mine(HttpContext ctx, McpClientStore clients, Guid id) => await clients.GetAsync(id, ctx.RequestAborted) is { } c && c.UserId == Who(ctx).UserId ? c : null;

        // Prueft Name, Enddatum und Hosts einer Eingabe; die Hosts muessen dem Benutzer gehoeren
        async Task<(string? Name, Dictionary<Guid, string>? Hosts, IResult? Fail)> Check(McpClientRequest body, HttpContext ctx, HostStore hosts, TimeProvider time)
        {
            if (AiRules.ValidateName(body.Name) is { } nameProblem) return (null, null, Error(400, nameProblem));
            if (McpRules.ValidateExpiry(body.ExpiresAt, time.GetUtcNow()) is { } expiryProblem) return (null, null, Error(400, expiryProblem));
            var (map, problem) = McpRules.ValidateHosts(body.Hosts?.Select(h => (h.Host, h.Level)));
            if (map is null) return (null, null, Error(400, problem!));
            var own = (await hosts.ListAsync(Who(ctx).UserId, ctx.RequestAborted)).Select(h => h.Id).ToHashSet();
            if (map.Keys.Any(h => !own.Contains(h))) return (null, null, Error(400, "Unbekannter Host.", "unknown_host"));
            return (body.Name!.Trim(), map, null);
        }

        app.MapGet("/api/mcp", async (HttpContext ctx, McpSettings settings, McpClientStore clients, HostStore hosts, TimeProvider time) =>
        {
            var me = Who(ctx).UserId;
            var list = await hosts.ListAsync(me, ctx.RequestAborted);
            var names = list.ToDictionary(h => h.Id, h => h.Name);
            var mine = (await clients.ListAsync(ctx.RequestAborted)).Where(c => c.UserId == me).Select(c => ToDto(c, names, time)).ToArray();
            return Results.Json(new McpStateDto(settings.Enabled, McpRules.RatePerMinute, mine, [.. list.Select(h => new McpHostOption(h.Id, h.Name))]), McpJson.Default.McpStateDto);
        });

        app.MapGet("/api/mcp/calls", async (HttpContext ctx, McpAuditStore audit) =>
        {
            var limit = int.TryParse(ctx.Request.Query["limit"], out var n) ? n : 30;
            return Results.Json(new McpCallsDto([.. (await audit.ListAsync(Who(ctx).UserId, limit, ctx.RequestAborted)).Select(c => new McpCallDto(c.At, c.Client, c.Tool, c.Host, c.Result))]), McpJson.Default.McpCallsDto);
        });

        app.MapPut("/api/mcp/enabled", async (EnabledRequest body, HttpContext ctx, McpSettings settings, SecurityAuditStore audit, HitCounter hits, TerminalShares shares) =>
        {
            if (Limited(ctx, hits)) return TooMany();
            if (body.Enabled is not { } on) return Error(400, "enabled fehlt.");
            await settings.SetEnabledAsync(on, ctx.RequestAborted);
            await Audit(audit, ctx, on ? "mcp.enable" : "mcp.disable");
            if (!on) await shares.EndWhereAsync(_ => true, "mcp-off");            // aus ist aus: auch jedes geteilte Terminal
            return Results.NoContent();
        });

        app.MapPost("/api/mcp/clients", async (McpClientRequest body, HttpContext ctx, McpClientStore clients, HostStore hosts, TimeProvider time, SecurityAuditStore audit, HitCounter hits) =>
        {
            if (Limited(ctx, hits)) return TooMany();
            var (name, map, fail) = await Check(body, ctx, hosts, time);
            if (fail is not null) return fail;
            if ((await clients.ListAsync(ctx.RequestAborted)).Count(c => c.UserId == Who(ctx).UserId) >= MaxClients) return Error(409, "Zu viele Zugänge.", "too_many");
            var (created, key) = await clients.CreateAsync(Who(ctx).UserId, name!, body.ExpiresAt, map!, ctx.RequestAborted);
            if (created is null) return Error(409, "Einen Zugang mit diesem Namen gibt es schon.", "name_taken");
            var names = (await hosts.ListAsync(Who(ctx).UserId, ctx.RequestAborted)).ToDictionary(h => h.Id, h => h.Name);
            await Audit(audit, ctx, "mcp.client.create", $"{created.Name}, {map!.Count} Host(s)");     // nie der Schluessel
            return Results.Json(new McpCreatedDto(ToDto(created, names, time), key!), McpJson.Default.McpCreatedDto, statusCode: 201);
        });

        app.MapPut("/api/mcp/clients/{id:guid}", async (Guid id, McpClientRequest body, HttpContext ctx, McpClientStore clients, HostStore hosts, TimeProvider time, SecurityAuditStore audit, HitCounter hits, TerminalShares shares) =>
        {
            if (Limited(ctx, hits)) return TooMany();
            if (await Mine(ctx, clients, id) is not { } existing) return Error(404, "Zugang nicht gefunden.", "not_found");
            // Ein Zugang ueber die KI-App behaelt seinen Namen (er kommt von der KI-App) und hat kein eigenes Enddatum: hier aendern sich nur die Hosts und ihre Stufen
            if (existing.IsVia) body = body with { Name = existing.Name, ExpiresAt = null };
            var (name, map, fail) = await Check(body, ctx, hosts, time);
            if (fail is not null) return fail;
            var (found, conflict) = await clients.UpdateAsync(id, name!, body.ExpiresAt, map!, ctx.RequestAborted);
            if (conflict) return Error(409, "Einen Zugang mit diesem Namen gibt es schon.", "name_taken");
            if (!found) return Error(404, "Zugang nicht gefunden.", "not_found");
            await Audit(audit, ctx, "mcp.client.edit", $"{name}, {map!.Count} Host(s)");
            await shares.EndWhereAsync(s => s.ClientId == id && !map.ContainsKey(s.HostId), "no_access");     // der Host ist dem Zugang entzogen
            return Results.NoContent();
        });

        app.MapPut("/api/mcp/clients/{id:guid}/active", async (Guid id, ActiveRequest body, HttpContext ctx, McpClientStore clients, SecurityAuditStore audit, HitCounter hits, TerminalShares shares) =>
        {
            if (Limited(ctx, hits)) return TooMany();
            if (body.Active is not { } active) return Error(400, "active fehlt.");
            if (await Mine(ctx, clients, id) is not { } c || !await clients.SetActiveAsync(id, active, ctx.RequestAborted)) return Error(404, "Zugang nicht gefunden.", "not_found");
            await Audit(audit, ctx, active ? "mcp.client.unblock" : "mcp.client.block", c.Name);
            if (!active) await shares.EndWhereAsync(s => s.ClientId == id, "blocked");
            return Results.NoContent();
        });

        app.MapPost("/api/mcp/clients/{id:guid}/key", async (Guid id, HttpContext ctx, McpClientStore clients, SecurityAuditStore audit, HitCounter hits) =>
        {
            if (Limited(ctx, hits)) return TooMany();
            if (await Mine(ctx, clients, id) is not { } c || await clients.RotateKeyAsync(id, ctx.RequestAborted) is not { } key) return Error(404, "Zugang nicht gefunden.", "not_found");
            await Audit(audit, ctx, "mcp.client.key", c.Name);
            return Results.Json(new McpKeyDto(key), McpJson.Default.McpKeyDto);
        });

        app.MapDelete("/api/mcp/clients/{id:guid}", async (Guid id, HttpContext ctx, McpClientStore clients, SecurityAuditStore audit, HitCounter hits, TerminalShares shares) =>
        {
            if (Limited(ctx, hits)) return TooMany();
            if (await Mine(ctx, clients, id) is not { } c || !await clients.DeleteAsync(id, ctx.RequestAborted)) return Error(404, "Zugang nicht gefunden.", "not_found");
            await Audit(audit, ctx, "mcp.client.delete", c.Name);
            await shares.EndWhereAsync(s => s.ClientId == id, "deleted");
            return Results.NoContent();
        });

        MapTerminalShares(app, Who, Limited, TooMany, Mine);
    }
}
