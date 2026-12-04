using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Backend.Services;
using JulOS.Frontend.Auth;

namespace JulOS.Frontend.Mcp;

/// <summary>
/// The person's side of the approvals (docs/TOOL-STATEMENTS.md): <c>/api/mcp/approvals</c> and the levels and the trust switch of a client per app. Behind the session and the origin check like everything else in <c>/api/mcp</c>; no key door ever
/// reaches these routes (a route-list test covers it). Every route matches the row's <c>user_id</c> to the session's user and answers 404 otherwise, the admin included.
/// <list type="bullet">
/// <item>Allow (<c>POST approvals/{id}/approve</c>) echoes the fingerprint the sheet showed. For a request marked dangerous it uses up a fresh second factor (<see cref="AuthService.StepUpConsumeAsync"/>), AFTER every other check so a wrong tap costs none; the statement then carries <c>stp</c>.
///   A routine request needs the session only. The mark "dangerous" comes from the AI app and is not trusted: the app's door refuses an approved dangerous call without <c>stp</c>, and the agent then asks again as dangerous.</item>
/// <item>Deny (<c>POST approvals/{id}/deny</c>, optional <c>stop</c>) needs no second factor (the safe direction); <c>stop</c> also sets this client to level read for the app and cancels its other open requests there.</item>
/// <item>Levels (<c>PUT clients/{id}/apps/{linkId}</c>, with the second factor by the generic rule): none, read, propose, only for apps the person holds a role in. Lowering from propose cancels the waiting and approved requests of that client in that app.</item>
/// <item>Trust (<c>PUT</c> on, <c>DELETE</c> off, <c>clients/{id}/trusted</c>): on needs the second factor, off goes at once (<see cref="StepUpPolicy"/> exempts the DELETE) and takes effect at the next statement.</item>
/// </list>
/// The history of security shows names and ids (<c>tool.approve</c>, <c>tool.deny</c>, <c>mcp.client.app</c>, <c>mcp.client.trust</c>), never a value.
/// </summary>
internal static class McpApprovalEndpoints
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private static ApprovalDto Dto(ToolProposal p) => new(p.Id, p.ClientName, p.AppName, p.Tool, p.Title, p.Danger, p.Fingerprint, p.State, p.Gone, p.Stp, p.ResultCode, p.CreatedAt, p.DecidedAt, p.UsableUntil);

    /// <summary>The connected apps a person holds a role in (the only ones a level can be set for): not revoked, with an enabled sign-in entry.</summary>
    internal static async Task<IReadOnlyList<McpAppOption>> AppsOfAsync(Guid userId, AppLinkStore links, OidcAppStore oidc, CancellationToken ct)
    {
        var result = new List<McpAppOption>();
        foreach (var link in await links.ListAsync(ct))
            if (link.RevokedAt is null && link.OidcAppId is { } id && await oidc.FindAsync(id, ct) is { Enabled: true } app && await oidc.RoleOfAsync(app, userId, ct) is not null)
                result.Add(new McpAppOption(link.Id, link.Name));
        return result;
    }

    public static void MapMcpApprovals(this IEndpointRouteBuilder app)
    {
        var log = app.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("McpApprovals");
        SessionIdentity Who(HttpContext ctx) => (SessionIdentity)ctx.Items[ApiGuard.IdentityKey]!;
        IResult NotFound() => McpEndpoints.Error(404, "Request not found.", "not_found");
        IResult Json<T>(T value, System.Text.Json.Serialization.Metadata.JsonTypeInfo<T> info, int status = 200) => Results.Json(value, info, statusCode: status);

        async Task Audit(SecurityAuditStore audit, HttpContext ctx, string evt, string detail)
        {
            log.LogWarning("MCP: {Event} by {User}: {Detail}", evt, Who(ctx).UserName, detail);
            try { await audit.AddAsync(Who(ctx).UserName, evt, detail, CancellationToken.None); }
            catch (Exception e) { log.LogError(e, "The security history could not be written"); }
        }

        bool Limited(HttpContext ctx, HitCounter hits) => !hits.Allow("tool-approve:" + Who(ctx).UserId, 30, Minute);
        IResult TooMany() => McpEndpoints.Error(429, "Too many requests, wait a moment.", "rate_limited");

        app.MapGet("/api/mcp/approvals", async (HttpContext ctx, ToolProposalStore store) =>
        {
            var me = Who(ctx).UserId;
            var open = await store.ListAsync(me, true, 50, ctx.RequestAborted);
            var recent = await store.ListAsync(me, false, 30, ctx.RequestAborted);
            return Json(new ApprovalListDto([.. open.Select(Dto)], [.. recent.Select(Dto)]), StatementJson.Default.ApprovalListDto);
        });

        app.MapGet("/api/mcp/approvals/{id:guid}", async (Guid id, HttpContext ctx, ToolProposalStore store, McpClientStore clients) =>
        {
            var me = Who(ctx).UserId;
            if (await store.GetAsync(me, id, ctx.RequestAborted) is not { } p) return NotFound();
            var values = p.State is "waiting" or "approved" ? await store.ValuesAsync(me, id, ctx.RequestAborted) : null;
            var kind = p.ClientId is { } cid && await clients.GetAsync(cid, ctx.RequestAborted) is { } c ? c.Kind : McpClientKind.Agent;
            return Json(new ApprovalDetailDto(Dto(p), values, p.Preview, p.Reason, kind, p.Danger == "dangerous"), StatementJson.Default.ApprovalDetailDto);
        });

        app.MapPost("/api/mcp/approvals/{id:guid}/approve", async (Guid id, ApproveRequest body, HttpContext ctx, ToolProposalStore store, McpClientStore clients, AuthService auth, SecurityAuditStore audit, HitCounter hits) =>
        {
            if (Limited(ctx, hits)) return TooMany();
            if (string.IsNullOrEmpty(body.Fingerprint) || body.Fingerprint.Length != 43) return McpEndpoints.Error(400, "The fingerprint is missing.", "bad_request");
            var who = Who(ctx);
            if (await store.GetAsync(who.UserId, id, ctx.RequestAborted) is not { } p) return NotFound();
            if (p.State != "waiting") return McpEndpoints.Error(409, "This request is not waiting any more.", "not_waiting");
            if (!CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(p.Fingerprint), Encoding.UTF8.GetBytes(body.Fingerprint))) return McpEndpoints.Error(409, "The values changed since you looked at them.", "fingerprint_mismatch");
            // the client must still be there, active, and at level propose for this app: a lowered level or a blocked client ends the request, so a late Allow runs nothing
            if (p.ClientId is not { } clientId || await clients.GetAsync(clientId, ctx.RequestAborted) is not { Active: true } client || client.UserId != who.UserId) return McpEndpoints.Error(409, "The access is gone or blocked.", "client_inactive");
            if (client.AppLevel(p.LinkId) != McpClientKind.LevelPropose) return McpEndpoints.Error(409, "The access may not ask for writes in this app any more.", "level_changed");
            var dangerous = p.Danger == "dangerous";
            // last, because it is used up: only a request marked dangerous asks for the second factor
            if (dangerous && !await auth.StepUpConsumeAsync(who, ctx.RequestAborted)) return McpEndpoints.Error(403, "Please confirm with the code from the authenticator app or with a passkey.", StepUpPolicy.Code);
            if (await store.ApproveAsync(who.UserId, id, body.Fingerprint, dangerous, ctx.RequestAborted) is not { } approved) return McpEndpoints.Error(409, "This request is not waiting any more.", "not_waiting");
            await Audit(audit, ctx, "tool.approve", $"{approved.Id}, {approved.AppName}, {approved.Tool}{(dangerous ? ", second factor" : "")}");
            return Json(Dto(approved), StatementJson.Default.ApprovalDto);
        });

        app.MapPost("/api/mcp/approvals/{id:guid}/deny", async (Guid id, DenyRequest? body, HttpContext ctx, ToolProposalStore store, McpClientStore clients, SecurityAuditStore audit, HitCounter hits) =>
        {
            if (Limited(ctx, hits)) return TooMany();
            var who = Who(ctx);
            if (await store.GetAsync(who.UserId, id, ctx.RequestAborted) is not { } p) return NotFound();
            if (await store.DenyAsync(who.UserId, id, ctx.RequestAborted) is null) return McpEndpoints.Error(409, "This request is not open any more.", "not_open");
            if (body?.Stop == true && p.ClientId is { } clientId && await clients.GetAsync(clientId, ctx.RequestAborted) is { } c && c.UserId == who.UserId && c.AppLevel(p.LinkId) == McpClientKind.LevelPropose)
            {
                await clients.SetAppLevelAsync(clientId, p.LinkId, McpClientKind.LevelRead, ctx.RequestAborted);
                await store.CancelOpenAsync(clientId, p.LinkId, "stopped", ctx.RequestAborted);
            }
            await Audit(audit, ctx, "tool.deny", $"{p.Id}, {p.AppName}, {p.Tool}{(body?.Stop == true ? ", stop" : "")}");
            return Results.NoContent();
        });

        app.MapPut("/api/mcp/clients/{id:guid}/apps/{linkId:guid}", async (Guid id, Guid linkId, AppLevelRequest body, HttpContext ctx, McpClientStore clients, ToolProposalStore store, AppLinkStore links,
            OidcAppStore oidc, SecurityAuditStore audit, HitCounter hits) =>
        {
            if (Limited(ctx, hits)) return TooMany();
            var me = Who(ctx).UserId;
            if (!McpClientKind.IsAppLevel(body.Level)) return McpEndpoints.Error(400, "The level is none, read or propose.", "bad_level");
            if (await clients.GetAsync(id, ctx.RequestAborted) is not { } c || c.UserId != me) return McpEndpoints.Error(404, "Access not found.", "not_found");
            if (!(await AppsOfAsync(me, links, oidc, ctx.RequestAborted)).Any(a => a.Id == linkId)) return McpEndpoints.Error(404, "App not found.", "not_found");
            if (!await clients.SetAppLevelAsync(id, linkId, body.Level!, ctx.RequestAborted)) return McpEndpoints.Error(404, "Access not found.", "not_found");
            // lowering from propose ends what waited or was approved for this client in this app
            if (body.Level != McpClientKind.LevelPropose) await store.CancelOpenAsync(id, linkId, "level_lowered", ctx.RequestAborted);
            await Audit(audit, ctx, "mcp.client.app", $"{c.Name}, {linkId}, {body.Level}");
            return Results.NoContent();
        });

        app.MapPut("/api/mcp/clients/{id:guid}/trusted", async (Guid id, HttpContext ctx, McpClientStore clients, SecurityAuditStore audit, HitCounter hits) =>
        {
            if (Limited(ctx, hits)) return TooMany();
            if (await clients.GetAsync(id, ctx.RequestAborted) is not { } c || c.UserId != Who(ctx).UserId || !await clients.SetTrustedAsync(id, true, ctx.RequestAborted)) return McpEndpoints.Error(404, "Access not found.", "not_found");
            await Audit(audit, ctx, "mcp.client.trust", c.Name);
            return Results.NoContent();
        });

        app.MapDelete("/api/mcp/clients/{id:guid}/trusted", async (Guid id, HttpContext ctx, McpClientStore clients, SecurityAuditStore audit, HitCounter hits) =>
        {
            if (Limited(ctx, hits)) return TooMany();
            if (await clients.GetAsync(id, ctx.RequestAborted) is not { } c || c.UserId != Who(ctx).UserId || !await clients.SetTrustedAsync(id, false, ctx.RequestAborted)) return McpEndpoints.Error(404, "Access not found.", "not_found");
            await Audit(audit, ctx, "mcp.client.untrust", c.Name);
            return Results.NoContent();
        });
    }
}
