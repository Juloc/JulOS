using System.Text;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Frontend.Auth;
using JulOS.Frontend.Hosts;

namespace JulOS.Frontend.Mcp;

/// <summary>
/// Die Seite des Besitzers fuer Vorschlaege von KI-Agenten (docs/MCP-PHASE2.md): <c>/api/mcp/proposals</c>, wie alles andere hinter ApiGuard (Sitzung, Origin). Freigeben braucht die frische Freigabe mit dem
/// zweiten Faktor (StepUpPolicy), Ablehnen nicht (es ist die sichere Richtung). Ein Zugang mit seinem Schluessel kommt hier nie hinein: er hat keine Sitzung. Jeder Weg sieht nur Vorschlaege des eigenen Benutzers;
/// ein fremder ist "nicht gefunden". Im Sicherheitsverlauf stehen Freigabe und Ablehnung mit Kennung und Aktion, nie eine Ausgabe.
/// </summary>
internal static class McpProposalEndpoints
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private static McpProposalDto Dto(McpProposal p) => new(p.Id, p.ClientName, p.HostId, p.HostName, p.Action, p.Target, p.TargetName, p.Lines, p.Reason, p.State, p.ResultCode, p.CreatedAt, p.DecidedAt, p.ExpiresAt);

    public static void MapMcpProposals(this IEndpointRouteBuilder app)
    {
        var log = app.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("McpProposals");
        SessionIdentity Who(HttpContext ctx) => (SessionIdentity)ctx.Items[ApiGuard.IdentityKey]!;

        async Task Audit(SecurityAuditStore audit, HttpContext ctx, string evt, McpProposal p)
        {
            var detail = $"{p.Id}, {p.Action}";
            log.LogWarning("MCP: {Event} von {User}: {Detail}", evt, Who(ctx).UserName, detail);
            try { await audit.AddAsync(Who(ctx).UserName, evt, detail, CancellationToken.None); }
            catch (Exception e) { log.LogError(e, "Sicherheitsverlauf fuer Vorschlag konnte nicht geschrieben werden"); }
        }

        IResult Json<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info, int status = 200) => Results.Json(value, info, statusCode: status);

        app.MapGet("/api/mcp/proposals", async (HttpContext ctx, McpProposalStore store, McpProposals svc) =>
        {
            var me = Who(ctx).UserId;
            var open = await store.ListAsync(me, true, 20, ctx.RequestAborted);
            var decided = new List<McpProposal>();
            foreach (var p in await store.ListAsync(me, false, 20, ctx.RequestAborted)) decided.Add(await svc.SyncAsync(p, ctx.RequestAborted));
            return Json(new McpProposalsDto([.. open.Where(p => p.ExpiresAt > DateTimeOffset.UtcNow).Select(Dto)], [.. decided.Select(Dto)]), McpJson.Default.McpProposalsDto);
        });

        app.MapGet("/api/mcp/proposals/{id:guid}", async (Guid id, HttpContext ctx, McpProposalStore store, McpProposals svc, HostActionService actions) =>
        {
            if (await store.GetAsync(Who(ctx).UserId, id, ctx.RequestAborted) is not { } found) return HostActionEndpoints.Fail(404, "proposal_not_found");
            var p = await svc.SyncAsync(found, ctx.RequestAborted);
            // Stufe und Warnungen wie im Aktionsblatt, solange der Vorschlag wartet; kann die Aktion jetzt nicht laufen, steht der Grund als Code da
            if (p.State != "waiting") return Json(new McpProposalDetailDto(Dto(p), null, null, null, null, null, null, null, null), McpJson.Default.McpProposalDetailDto);
            var (conf, denied) = await actions.PreviewAsync(p.UserId, p.HostId, p.Action, p.Target, false, ctx.RequestAborted);
            return Json(conf is null
                ? new McpProposalDetailDto(Dto(p), denied!.Code, null, null, null, null, null, null, null)
                : new McpProposalDetailDto(Dto(p), null, conf.Confirm.LevelName, conf.Confirm.ModeName, conf.Confirm.Warn, conf.Confirm.Critical, conf.TypeToConfirm, conf.Warnings, conf.Options), McpJson.Default.McpProposalDetailDto);
        });

        app.MapPost("/api/mcp/proposals/{id:guid}/approve", async (Guid id, McpApproveRequest? body, HttpContext ctx, McpProposals svc, SecurityAuditStore audit, HitCounter hits) =>
        {
            if (!hits.Allow("mcp-approve:" + Who(ctx).UserId, HostActionEndpoints.PerMinute, Minute)) return HostActionEndpoints.Fail(429, "rate_limited");
            var (p, denied) = await svc.ApproveAsync(Who(ctx), id, body?.Acknowledged == true, body?.Typed, body?.Full == true, ctx.RequestAborted);
            if (p is null) return HostActionEndpoints.Fail(denied!);
            await Audit(audit, ctx, "mcp.proposal.approve", p);
            return Json(new McpApproved(p.Job ?? "", p.State), McpJson.Default.McpApproved, 202);
        });

        app.MapPost("/api/mcp/proposals/{id:guid}/deny", async (Guid id, HttpContext ctx, McpProposals svc, SecurityAuditStore audit, HitCounter hits) =>
        {
            if (!hits.Allow("mcp-approve:" + Who(ctx).UserId, HostActionEndpoints.PerMinute, Minute)) return HostActionEndpoints.Fail(429, "rate_limited");
            var (p, denied) = await svc.DenyAsync(Who(ctx).UserId, id, ctx.RequestAborted);
            if (p is null) return HostActionEndpoints.Fail(denied!);
            await Audit(audit, ctx, "mcp.proposal.deny", p);
            return Results.NoContent();
        });
    }
}

/// <summary>Der Minutentakt fuer Vorschlaege: abgelaufene markieren, das Ende laufender nachtragen.</summary>
internal sealed class McpProposalWorker(McpProposals proposals, ILogger<McpProposalWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try { await proposals.TickAsync(stoppingToken); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { log.LogWarning("Vorschlaege der KI-Agenten: Takt fehlgeschlagen ({Type})", e.GetType().Name); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }
}
