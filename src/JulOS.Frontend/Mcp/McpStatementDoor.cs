using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using System.Text.Json.Serialization.Metadata;
using System.Text.RegularExpressions;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Backend.Services;
using JulOS.Frontend.Link;
using Microsoft.AspNetCore.Http.Features;
using Microsoft.IdentityModel.Tokens;

namespace JulOS.Frontend.Mcp;

/// <summary>
/// The key doors for hub statements and approvals (docs/TOOL-STATEMENTS.md), under <c>/api/tools/v1</c>. Only the AI app's key comes in (scope <c>statements</c>, see <see cref="ToolKeyAuth"/>), without a cookie: <see cref="Auth.ApiGuard"/> lets exactly the pairs
/// of <see cref="IsKeyPath"/> through, and every handler caps its own body. The AI app never picks a mode, a person or a hash: JulOS finds the person from <c>sub</c> (and says "not found" for every reason), the client from its own records, the mode from the
/// client's level and kind (<see cref="ToolModeRules"/>), and the fingerprint from the arguments the AI app sends. Nothing here logs or stores a value: the history holds names and result codes only.
/// <list type="bullet">
/// <item><c>POST statement</c>: signs the hub statement (<see cref="OidcTokens.CreateToolStatement"/>) for one call.</item>
/// <item><c>POST proposals</c>: an agent asks the person to approve a write. The request waits until the person answers; it never expires while waiting.</item>
/// <item><c>GET proposals/{id}?wait=</c>: the state (never values), long poll up to 25 s.</item>
/// <item><c>POST proposals/{id}/gone</c>: the agent stopped waiting; Allow still runs the request.</item>
/// <item><c>POST proposals/{id}/values</c>: for the AI app's worker, the approved values of a "gone" request, once, then wiped.</item>
/// <item><c>POST proposals/{id}/end</c>: the AI app is done; the values are wiped.</item>
/// </list>
/// </summary>
internal sealed class McpStatementDoor(ToolKeyAuth auth, AppLinkStore links, OidcAppStore oidcApps, UserStore users, McpClientStore clients, ToolProposalStore proposals, ToolAskNotifier notifier,
    OidcKeys keys, OidcIssuer issuer, McpAuditStore audit, HitCounter hits, TimeProvider time, ILogger<McpStatementDoor> log)
{
    public const string Base = "/api/tools/v1";
    public const string Scope = "statements";
    public const int BodyCap = 16 * 1024, SmallBodyCap = 1024, MaxApp = 200;
    public const int PerClientPerMinute = 120, PerKeyPerMinute = 600, MaxOpenWaitsPerKey = 20, MaxWaitSeconds = 25;
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);
    private static readonly Regex ToolShape = new("^[A-Za-z0-9_.:/-]{1,64}$", RegexOptions.Compiled), CodeShape = new("^[a-z0-9_]{1,64}$", RegexOptions.Compiled);

    private readonly ConcurrentDictionary<Guid, int> _openWaits = new();

    // ---------------------------------------------------------------- paths

    /// <summary>
    /// The exact method and path pairs that need no cookie. Never a prefix: a new route under /api/tools/v1 is behind the session until it is listed here, and the route list is checked by a test.
    /// </summary>
    public static bool IsKeyPath(string method, PathString path)
    {
        var p = path.Value ?? "";
        if (HttpMethods.IsPost(method) && (p == Base + "/statement" || p == Base + "/proposals")) return true;
        var rest = p.StartsWith(Base + "/proposals/", StringComparison.Ordinal) ? p[(Base.Length + "/proposals/".Length)..] : null;
        if (rest is null) return false;
        var parts = rest.Split('/');
        if (parts[0].Length != 36 || !Guid.TryParse(parts[0], out _)) return false;
        if (parts.Length == 1) return HttpMethods.IsGet(method);
        return parts.Length == 2 && HttpMethods.IsPost(method) && parts[1] is "end" or "gone" or "values";
    }

    public static void Map(IEndpointRouteBuilder app)
    {
        app.MapPost(Base + "/statement", (HttpContext ctx, McpStatementDoor d) => d.StatementAsync(ctx));
        app.MapPost(Base + "/proposals", (HttpContext ctx, McpStatementDoor d) => d.ProposeAsync(ctx));
        app.MapGet(Base + "/proposals/{id:guid}", (Guid id, HttpContext ctx, McpStatementDoor d) => d.StateAsync(ctx, id));
        app.MapPost(Base + "/proposals/{id:guid}/end", (Guid id, HttpContext ctx, McpStatementDoor d) => d.EndAsync(ctx, id));
        app.MapPost(Base + "/proposals/{id:guid}/gone", (Guid id, HttpContext ctx, McpStatementDoor d) => d.GoneAsync(ctx, id));
        app.MapPost(Base + "/proposals/{id:guid}/values", (Guid id, HttpContext ctx, McpStatementDoor d) => d.ValuesAsync(ctx, id));
    }

    // ---------------------------------------------------------------- answers

    private static async Task Json<T>(HttpContext ctx, int status, T value, JsonTypeInfo<T> info)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-store";
        await ctx.Response.WriteAsync(JsonSerializer.Serialize(value, info), Encoding.UTF8);
    }

    private static Task Fail(HttpContext ctx, DoorFail f)
    {
        if (f.RetryAfter is { } s) ctx.Response.Headers.RetryAfter = s.ToString();
        return Json(ctx, f.Status, new DoorErrorBody(new DoorErrorDto(f.Code, f.Message)), StatementJson.Default.DoorErrorBody);
    }

    private static readonly DoorFail NotFound = new(404, "not_found", "Not found."), BadRequest = new(400, "bad_request", "The body is missing or not valid JSON.");

    /// <summary>Reads a JSON body with its own cap (the guard sets none for these paths): a declared length over the cap is refused at once, and the stream is limited too.</summary>
    private static async Task<(T? Value, DoorFail? Fail)> ReadBodyAsync<T>(HttpContext ctx, int cap, JsonTypeInfo<T> info) where T : class
    {
        if (ctx.Request.ContentLength is { } len && len > cap) return (null, new(413, "request_too_large", "The request is too large."));
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = cap;
        try
        {
            var v = await JsonSerializer.DeserializeAsync(ctx.Request.Body, info, ctx.RequestAborted);
            return v is null ? (null, BadRequest) : (v, null);
        }
        catch (JsonException) { return (null, BadRequest); }
        catch (BadHttpRequestException) { return (null, new(413, "request_too_large", "The request is too large.")); }
    }

    /// <summary>Routes that take no body still get a small cap, so nothing large is ever read from them.</summary>
    private static void CapBody(HttpContext ctx)
    {
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = SmallBodyCap;
    }

    private async Task Audit(McpClient c, string tool, string? app, string result)
    {
        try { await audit.AddAsync(c.UserId, c.Name, tool, app, result, CancellationToken.None); }
        catch (Exception e) when (e is Npgsql.NpgsqlException or InvalidOperationException) { log.LogError(e, "Statements: the history could not be written"); }
    }

    // ---------------------------------------------------------------- the shared steps

    private sealed record Target(AppLink Link, OidcApp App, Guid UserId, Guid Sub, McpClient Client);

    /// <summary>
    /// App, person and client, in the plan's order. App, person and role share ONE refusal (404 not_found) so a caller cannot tell an unknown person from one without a role; a client that belongs to someone else is
    /// <c>person_mismatch</c>; a new client is made for THIS person with the kind the call names (the kind is fixed from then on); a blocked client and level none are refused. Nothing is made for a person that fails.
    /// </summary>
    private async Task<(Target? Target, DoorFail? Fail)> ResolveAsync(ToolCaller caller, Guid? sub, string? appOrigin, string? kind, CancellationToken ct)
    {
        if (sub is null || string.IsNullOrWhiteSpace(appOrigin) || appOrigin.Length > MaxApp || !McpClientKind.IsKind(kind)) return (null, new(400, "bad_request", "sub, app and kind are required (kind: agent or assistant)."));
        var link = await links.FindByOriginAsync(appOrigin.Trim(), ct);
        if (link is null || link.RevokedAt is not null || link.OidcAppId is not { } oidcId || link.Id == caller.Link.Id || link.AiAppId == caller.App.Id) return (null, NotFound);
        if (await oidcApps.FindAsync(oidcId, ct) is not { Enabled: true } app) return (null, NotFound);
        if (await users.IdBySubAsync(sub.Value, ct) is not { } userId) return (null, NotFound);
        if (await oidcApps.RoleOfAsync(app, userId, ct) is null) return (null, NotFound);

        var client = await clients.FindViaAsync(caller.App.Id, caller.ClientId, ct);
        if (client is null)
        {
            if ((await clients.ListAsync(ct)).Count(c => c.UserId == userId) >= McpEndpoints.MaxClients) return (null, new(409, "too_many", "Too many accesses for this person."));
            try { client = await clients.CreateViaAsync(userId, caller.App.Id, caller.ClientId, McpGateway.ViaPrefix + caller.ClientName, ct, kind!); }
            catch (InvalidOperationException) { return (null, new(409, "name_taken", "A client of this name exists.")); }
            log.LogInformation("Statements: a new access through the AI app ({Name}, {Kind})", client.Name, client.Kind);
        }
        else if (client.UserId != userId) { await Audit(client, "-", link.Name, "person_mismatch"); return (null, new(403, "person_mismatch", "This client belongs to another person.")); }
        if (!client.Active) { await Audit(client, "-", link.Name, "client_blocked"); return (null, new(403, "client_blocked", "This access is blocked.")); }
        return (new Target(link, app, userId, sub.Value, client), null);
    }

    private bool Allowed(ToolCaller caller) =>
        hits.Allow("stmt-key:" + caller.App.Id, PerKeyPerMinute, Minute) && hits.Allow($"stmt-client:{caller.App.Id:N}:{caller.ClientId}", PerClientPerMinute, Minute);

    private static readonly DoorFail RateLimited = new(429, "rate_limited", "Too many requests, slow down.", 15);

    /// <summary>The arguments as JulOS will hash them: the fingerprint, or the refusal. Nothing is made of arguments JulOS cannot hash.</summary>
    private static (string? Fingerprint, string? Json, DoorFail? Fail) Hash(JsonElement? arguments)
    {
        var a = arguments ?? default;
        try
        {
            if (ToolArgs.Refusal(a) is { } problem) return (null, null, new(400, "bad_args", problem));
            return (ToolArgs.Fingerprint(a), a.ValueKind is JsonValueKind.Undefined or JsonValueKind.Null ? "{}" : a.GetRawText(), null);
        }
        catch (FormatException e) { return (null, null, new(400, "bad_args", e.Message)); }
    }

    private async Task<SecurityKey?> SigningKeyAsync(CancellationToken ct)
    {
        if (!keys.Available || issuer.Value is null) return null;
        try { return await keys.ActiveAsync(ct); } catch (OidcKeysUnusableException) { return null; }
    }

    private static readonly DoorFail SigningUnavailable = new(503, "signing_unavailable", "JulOS cannot sign statements now.");

    // ---------------------------------------------------------------- POST statement

    public async Task StatementAsync(HttpContext ctx)
    {
        var ct = ctx.RequestAborted;
        var (caller, fail) = await auth.AuthenticateAsync(ctx, Scope);
        if (fail is not null) { await Fail(ctx, fail); return; }
        var (body, bad) = await ReadBodyAsync(ctx, BodyCap, StatementJson.Default.StatementRequest);
        if (bad is not null) { await Fail(ctx, bad); return; }
        if (!Allowed(caller!)) { await Fail(ctx, RateLimited); return; }
        if (body!.Tool is null || !ToolShape.IsMatch(body.Tool)) { await Fail(ctx, new(400, "bad_request", "tool is missing or not a tool name (1 to 64 characters: A-Z a-z 0-9 _ . : / -).")); return; }
        var (fingerprint, _, badArgs) = Hash(body.Arguments);
        if (badArgs is not null) { await Fail(ctx, badArgs); return; }
        if (await SigningKeyAsync(ct) is not { } signing) { await Fail(ctx, SigningUnavailable); return; }

        var (t, refused) = await ResolveAsync(caller!, body.Sub, body.App, body.Kind, ct);
        if (refused is not null) { await Fail(ctx, refused); return; }
        var (link, client) = (t!.Link, t.Client);
        var level = client.AppLevel(link.Id);
        if (level == McpClientKind.LevelNone) { await Audit(client, body.Tool, link.Name, "not_permitted"); await Fail(ctx, new(403, "not_permitted", "This client may not use this app.")); return; }

        var isMethod = ToolModeRules.IsMethod(body.Tool);
        ToolProposal? taken = null;
        if (body.Proposal is { } proposalId)
        {
            // a given approval is never quietly replaced by a lower mode: it is taken for exactly this call, or the call is refused
            if (isMethod) { await Fail(ctx, new(400, "bad_request", "A method has no approval.")); return; }
            if (level == McpClientKind.LevelPropose) taken = await proposals.TakeApprovedAsync(proposalId, t.UserId, client.Id, link.Id, body.Tool, fingerprint!, ct);
            if (taken is null) { await Audit(client, body.Tool, link.Name, "approval_not_usable"); await Fail(ctx, new(409, "approval_not_usable", "The approval cannot be used for this call.")); return; }
        }
        var mode = ToolModeRules.Decide(isMethod, level, client.Kind, body.Outside ?? true, client.Trusted, taken is not null);

        var now = time.GetUtcNow();
        var claims = new ToolStatementClaims(issuer.Value!, link.Origin, t.Sub.ToString(), AiLinkService.StatementAzp, caller!.ClientId, client.Name, body.Tool, fingerprint!, mode, taken?.Stp == true, OidcRules.NewJti(), now);
        var jwt = OidcTokens.CreateToolStatement(claims, signing);
        await Audit(client, body.Tool, link.Name, "stmt:" + mode);
        await Json(ctx, 200, new StatementResponse(jwt, mode, now + OidcTokens.ToolStatementLifetime), StatementJson.Default.StatementResponse);
    }

    // ---------------------------------------------------------------- POST proposals

    public async Task ProposeAsync(HttpContext ctx)
    {
        var ct = ctx.RequestAborted;
        var (caller, fail) = await auth.AuthenticateAsync(ctx, Scope);
        if (fail is not null) { await Fail(ctx, fail); return; }
        var (body, bad) = await ReadBodyAsync(ctx, BodyCap, StatementJson.Default.ProposalRequest);
        if (bad is not null) { await Fail(ctx, bad); return; }
        if (!Allowed(caller!)) { await Fail(ctx, RateLimited); return; }
        if (body!.Tool is null || !ToolShape.IsMatch(body.Tool) || ToolModeRules.IsMethod(body.Tool)) { await Fail(ctx, new(400, "bad_request", "tool is missing or not a tool name.")); return; }
        if (body.Danger == "critical") { await Fail(ctx, new(400, "critical_refused", "A critical tool is never run on an approval.")); return; }
        if (body.Danger is not ("routine" or "dangerous")) { await Fail(ctx, new(400, "bad_request", "danger must be routine or dangerous.")); return; }
        var (fingerprint, json, badArgs) = Hash(body.Arguments);
        if (badArgs is not null) { await Fail(ctx, badArgs); return; }
        if (Encoding.UTF8.GetByteCount(json!) > ToolProposalStore.MaxArgumentsBytes) { await Fail(ctx, new(400, "bad_args", "The arguments are larger than 8 KB.")); return; }
        if (!proposals.CanSeal) { await Fail(ctx, SigningUnavailable); return; }

        var (t, refused) = await ResolveAsync(caller!, body.Sub, body.App, body.Kind, ct);
        if (refused is not null) { await Fail(ctx, refused); return; }
        var (link, client) = (t!.Link, t.Client);
        if (client.AppLevel(link.Id) != McpClientKind.LevelPropose) { await Audit(client, body.Tool, link.Name, "not_permitted"); await Fail(ctx, new(403, "not_permitted", "This client may not ask for writes in this app.")); return; }

        var (result, row) = await proposals.AddAsync(t.UserId, client.Id, client.Name, link.Id, link.Name, body.Tool, body.Title, body.Danger, fingerprint!, json!, body.Preview, body.Reason, ct);
        if (result == ProposalAdd.Limit) { await Audit(client, body.Tool, link.Name, "propose:limit"); await Fail(ctx, new(429, "too_many_waiting", "Too many requests are waiting for the person.", 60)); return; }
        if (row is null) { await Fail(ctx, NotFound); return; }
        var notified = row.Notified ?? "none";
        if (result == ProposalAdd.Created)
        {
            await Audit(client, body.Tool, link.Name, "propose:waiting");
            try { notified = await notifier.NotifyNewAsync(row, ct); }
            catch (Exception e) when (e is not OperationCanceledException) { log.LogWarning("Statements: the push for a request failed ({Type})", e.GetType().Name); notified = "none"; }
        }
        await Json(ctx, result == ProposalAdd.Created ? 201 : 200, new ProposalResponse(row.Id, row.State, notified), StatementJson.Default.ProposalResponse);
    }

    // ---------------------------------------------------------------- routes of one request (own client only)

    private async Task<(McpClient? Client, ToolProposal? Row, DoorFail? Fail)> OwnAsync(HttpContext ctx, Guid id)
    {
        var (caller, fail) = await auth.AuthenticateAsync(ctx, Scope);
        if (fail is not null) return (null, null, fail);
        if (!Allowed(caller!)) return (null, null, RateLimited);
        var client = await clients.FindViaAsync(caller!.App.Id, caller.ClientId, ctx.RequestAborted);
        var row = client is null ? null : await proposals.GetForClientAsync(client.Id, id, ctx.RequestAborted);
        return row is null ? (null, null, NotFound) : (client, row, null);          // another client's request is "not found", like an unknown one
    }

    public async Task StateAsync(HttpContext ctx, Guid id)
    {
        var ct = ctx.RequestAborted;
        var (client, row, fail) = await OwnAsync(ctx, id);
        if (fail is not null) { await Fail(ctx, fail); return; }
        var wait = int.TryParse(ctx.Request.Query["wait"], out var w) ? Math.Clamp(w, 0, MaxWaitSeconds) : 0;
        if (wait > 0 && row!.State is "waiting" or "approved" or "used")
        {
            var key = client!.ViaAppId;        // never more than 20 open waits per key
            if (_openWaits.AddOrUpdate(key, 1, (_, n) => n + 1) > MaxOpenWaitsPerKey) { _openWaits.AddOrUpdate(key, 0, (_, n) => n - 1); await Fail(ctx, new(429, "too_many_waits", "Too many open waits.", 5)); return; }
            try
            {
                var until = time.GetUtcNow().AddSeconds(wait);
                var first = row.State;
                while (row!.State == first && time.GetUtcNow() < until)
                {
                    await Task.Delay(TimeSpan.FromSeconds(2), time, ct);
                    row = await proposals.GetForClientAsync(client.Id, id, ct) ?? row;
                }
            }
            catch (OperationCanceledException) { return; }
            finally { _openWaits.AddOrUpdate(key, 0, (_, n) => Math.Max(0, n - 1)); }
        }
        await Json(ctx, 200, new ProposalStateResponse(row!.State, row.Gone, row.DecidedAt, row.UsableUntil, row.ResultCode), StatementJson.Default.ProposalStateResponse);
    }

    public async Task EndAsync(HttpContext ctx, Guid id)
    {
        var (client, row, fail) = await OwnAsync(ctx, id);
        if (fail is not null) { await Fail(ctx, fail); return; }
        var (body, bad) = await ReadBodyAsync(ctx, SmallBodyCap, StatementJson.Default.EndRequest);
        if (bad is not null) { await Fail(ctx, bad); return; }
        if (body!.Code is null || !CodeShape.IsMatch(body.Code)) { await Fail(ctx, new(400, "bad_request", "code is missing or not [a-z0-9_]{1,64}.")); return; }
        var ended = await proposals.EndAsync(client!.Id, id, body.Code, ctx.RequestAborted);
        if (ended is not null) await Audit(client, row!.Tool, row.AppName, "propose:" + ended.State);
        ctx.Response.StatusCode = 204;          // a second end is a no-op: the first counts
    }

    public async Task GoneAsync(HttpContext ctx, Guid id)
    {
        CapBody(ctx);
        var (client, row, fail) = await OwnAsync(ctx, id);
        if (fail is not null) { await Fail(ctx, fail); return; }
        await proposals.MarkGoneAsync(client!.Id, id, ctx.RequestAborted);
        if (row!.State is "waiting" or "approved") await Audit(client, row.Tool, row.AppName, "propose:gone");
        ctx.Response.StatusCode = 204;
    }

    public async Task ValuesAsync(HttpContext ctx, Guid id)
    {
        CapBody(ctx);
        var (client, row, fail) = await OwnAsync(ctx, id);
        if (fail is not null) { await Fail(ctx, fail); return; }
        if (await proposals.TakeValuesAsync(client!.Id, id, ctx.RequestAborted) is not { } taken) { await Fail(ctx, new(409, "values_not_available", "The values are not available (not gone, not approved, used up, or taken before).")); return; }
        using var doc = JsonDocument.Parse(taken.Arguments);
        await Audit(client, row!.Tool, row.AppName, "propose:values_taken");
        await Json(ctx, 200, new ProposalValuesResponse(taken.Tool, doc.RootElement.Clone()), StatementJson.Default.ProposalValuesResponse);
    }
}
