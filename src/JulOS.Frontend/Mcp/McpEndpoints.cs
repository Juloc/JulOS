using System.Text;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Frontend.Ai;
using JulOS.Frontend.Auth;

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
        services.AddSingleton<McpProposalStore>();
        services.AddSingleton<McpProposals>();
        services.AddHostedService<McpProposalWorker>();
        services.AddSingleton<McpTools>();
        services.AddSingleton(_ => AppInfo.From(typeof(Program).Assembly, Environment.GetEnvironmentVariable("JULOS_BUILD_DATE")));
        services.AddSingleton<McpGateway>();
        return services;
    }

    public static void MapMcp(this IEndpointRouteBuilder app)
    {
        app.MapPost(McpGateway.Path, (HttpContext ctx, McpGateway gw) => gw.HandleAsync(ctx));
        MapAdmin(app);
        app.MapMcpProposals();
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
                [.. c.Hosts.Where(h => names.ContainsKey(h.Key)).OrderBy(h => names[h.Key], StringComparer.OrdinalIgnoreCase).Select(h => new McpClientHostDto(h.Key, names[h.Key], h.Value, c.LogsFree?.Contains(h.Key) == true))]);

        // Zugaenge eines anderen Benutzers sind hier nicht zu sehen und nicht zu aendern
        async Task<McpClient?> Mine(HttpContext ctx, McpClientStore clients, Guid id) => await clients.GetAsync(id, ctx.RequestAborted) is { } c && c.UserId == Who(ctx).UserId ? c : null;

        // Prueft Name, Enddatum und Hosts einer Eingabe; die Hosts muessen dem Benutzer gehoeren
        async Task<(string? Name, Dictionary<Guid, string>? Hosts, HashSet<Guid>? LogsFree, IResult? Fail)> Check(McpClientRequest body, HttpContext ctx, HostStore hosts, TimeProvider time)
        {
            if (AiRules.ValidateName(body.Name) is { } nameProblem) return (null, null, null, Error(400, nameProblem));
            if (McpRules.ValidateExpiry(body.ExpiresAt, time.GetUtcNow()) is { } expiryProblem) return (null, null, null, Error(400, expiryProblem));
            var (map, free, problem) = McpRules.ValidateHosts(body.Hosts?.Select(h => (h.Host, h.Level, h.LogsFree == true)));
            if (map is null) return (null, null, null, Error(400, problem!));
            var own = (await hosts.ListAsync(Who(ctx).UserId, ctx.RequestAborted)).Select(h => h.Id).ToHashSet();
            if (map.Keys.Any(h => !own.Contains(h))) return (null, null, null, Error(400, "Unbekannter Host.", "unknown_host"));
            return (body.Name!.Trim(), map, free, null);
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

        app.MapPut("/api/mcp/enabled", async (EnabledRequest body, HttpContext ctx, McpSettings settings, SecurityAuditStore audit, HitCounter hits) =>
        {
            if (Limited(ctx, hits)) return TooMany();
            if (body.Enabled is not { } on) return Error(400, "enabled fehlt.");
            await settings.SetEnabledAsync(on, ctx.RequestAborted);
            await Audit(audit, ctx, on ? "mcp.enable" : "mcp.disable");
            return Results.NoContent();
        });

        app.MapPost("/api/mcp/clients", async (McpClientRequest body, HttpContext ctx, McpClientStore clients, HostStore hosts, TimeProvider time, SecurityAuditStore audit, HitCounter hits) =>
        {
            if (Limited(ctx, hits)) return TooMany();
            var (name, map, free, fail) = await Check(body, ctx, hosts, time);
            if (fail is not null) return fail;
            if ((await clients.ListAsync(ctx.RequestAborted)).Count(c => c.UserId == Who(ctx).UserId) >= MaxClients) return Error(409, "Zu viele Zugänge.", "too_many");
            var (created, key) = await clients.CreateAsync(Who(ctx).UserId, name!, body.ExpiresAt, map!, free!, ctx.RequestAborted);
            if (created is null) return Error(409, "Einen Zugang mit diesem Namen gibt es schon.", "name_taken");
            var names = (await hosts.ListAsync(Who(ctx).UserId, ctx.RequestAborted)).ToDictionary(h => h.Id, h => h.Name);
            await Audit(audit, ctx, "mcp.client.create", $"{created.Name}, {map!.Count} Host(s)");     // nie der Schluessel
            return Results.Json(new McpCreatedDto(ToDto(created, names, time), key!), McpJson.Default.McpCreatedDto, statusCode: 201);
        });

        app.MapPut("/api/mcp/clients/{id:guid}", async (Guid id, McpClientRequest body, HttpContext ctx, McpClientStore clients, HostStore hosts, TimeProvider time, SecurityAuditStore audit, HitCounter hits) =>
        {
            if (Limited(ctx, hits)) return TooMany();
            if (await Mine(ctx, clients, id) is null) return Error(404, "Zugang nicht gefunden.", "not_found");
            var (name, map, free, fail) = await Check(body, ctx, hosts, time);
            if (fail is not null) return fail;
            var (found, conflict) = await clients.UpdateAsync(id, name!, body.ExpiresAt, map!, free!, ctx.RequestAborted);
            if (conflict) return Error(409, "Einen Zugang mit diesem Namen gibt es schon.", "name_taken");
            if (!found) return Error(404, "Zugang nicht gefunden.", "not_found");
            await Audit(audit, ctx, "mcp.client.edit", $"{name}, {map!.Count} Host(s)");
            return Results.NoContent();
        });

        app.MapPut("/api/mcp/clients/{id:guid}/active", async (Guid id, ActiveRequest body, HttpContext ctx, McpClientStore clients, SecurityAuditStore audit, HitCounter hits) =>
        {
            if (Limited(ctx, hits)) return TooMany();
            if (body.Active is not { } active) return Error(400, "active fehlt.");
            if (await Mine(ctx, clients, id) is not { } c || !await clients.SetActiveAsync(id, active, ctx.RequestAborted)) return Error(404, "Zugang nicht gefunden.", "not_found");
            await Audit(audit, ctx, active ? "mcp.client.unblock" : "mcp.client.block", c.Name);
            return Results.NoContent();
        });

        app.MapPost("/api/mcp/clients/{id:guid}/key", async (Guid id, HttpContext ctx, McpClientStore clients, SecurityAuditStore audit, HitCounter hits) =>
        {
            if (Limited(ctx, hits)) return TooMany();
            if (await Mine(ctx, clients, id) is not { } c || await clients.RotateKeyAsync(id, ctx.RequestAborted) is not { } key) return Error(404, "Zugang nicht gefunden.", "not_found");
            await Audit(audit, ctx, "mcp.client.key", c.Name);
            return Results.Json(new McpKeyDto(key), McpJson.Default.McpKeyDto);
        });

        app.MapDelete("/api/mcp/clients/{id:guid}", async (Guid id, HttpContext ctx, McpClientStore clients, SecurityAuditStore audit, HitCounter hits) =>
        {
            if (Limited(ctx, hits)) return TooMany();
            if (await Mine(ctx, clients, id) is not { } c || !await clients.DeleteAsync(id, ctx.RequestAborted)) return Error(404, "Zugang nicht gefunden.", "not_found");
            await Audit(audit, ctx, "mcp.client.delete", c.Name);
            return Results.NoContent();
        });
    }
}
