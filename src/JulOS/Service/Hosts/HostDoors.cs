using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Service;
using Base.Web;
using JulOS.Hub;
using JulOS.Links;
using JulOS.Tools;

namespace JulOS.Hosts;

/// <summary>
/// The doors of the machines part that are no pages: the agent's three (enrolment, link, files; the SAME paths and answers as the old JulOS, because installed agents have them built in) and the door for apps (<c>GET /api/hosts/v1</c>, decision 56).
/// The doors only read the request and write the answer; the rules are the services (<see cref="RedeemAgentCode"/>, <see cref="FindAgent"/>, <see cref="TouchAgent"/>, <see cref="ReadHostsForApp"/>). Refusals of the agent's doors are <c>{"error": "..."}</c>, the shape the agent reads.
/// </summary>
internal static class HostDoors
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    /// <summary>The check of the own door under <c>/api/agent-link</c> (SEC-07): it asks nothing of the browser (no session, no Origin, no form token). The proof is the one-time code or the token, compared by its hash in the service right after (so a wrong one is counted per address and answered with the old status).</summary>
    public static ValueTask<bool> CheckAgent(HttpContext ctx) =>
        ValueTask.FromResult(ctx.Request.Path.Equals(HostPaths.Enroll, StringComparison.OrdinalIgnoreCase) || ctx.Request.Headers.Authorization.ToString().StartsWith("Bearer " + AgentCredentials.TokenPrefix, StringComparison.Ordinal));

    /// <summary>The check of the door for apps: the key of a connected app with the right <c>hosts</c>.</summary>
    public static ValueTask<bool> CheckApp(HttpContext ctx) => ctx.RequestServices.GetRequiredService<ConnectedApps>().PassAsync(ctx, LinkRules.Hosts);

    /// <summary>The check of the agent door for apps: the key of a connected app with the right <c>agent</c>.</summary>
    public static ValueTask<bool> CheckForward(HttpContext ctx) => ctx.RequestServices.GetRequiredService<ConnectedApps>().PassAsync(ctx, LinkRules.Agent);

    public static void MapHostDoors(this IEndpointRouteBuilder app)
    {
        app.MapPost(HostPaths.Enroll, ctx => Enroll(ctx)).ExcludeFromDescription();
        app.MapGet(HostPaths.Link, ctx => Link(ctx)).ExcludeFromDescription();
        app.MapGet(HostPaths.FilePattern, ctx => File(ctx)).ExcludeFromDescription();
        app.MapGet(HostPaths.AppPrefix, ctx => ListForApp(ctx)).ExcludeFromDescription();
        app.MapPost(HostPaths.ForwardPattern, ctx => Forward(ctx)).ExcludeFromDescription();
    }

    /// <summary>The address the tries are counted by: the base's key (an IPv4 address inside IPv6 folded, an IPv6 one cut to its /64), the same one <c>ConnectedApps</c> counts its tries by (SEC-07), so a caller cannot get a fresh count by changing the low bits of its address.</summary>
    private static string Ip(HttpContext ctx) => ctx.RequestServices.GetRequiredService<IClientReader>().Read(ctx).Address;

    private static RequestScope Scope(HttpContext ctx)
    {
        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        scope.SetClient(ctx.RequestServices.GetRequiredService<IClientReader>().Read(ctx));
        return scope;
    }

    private static async Task Text(HttpContext ctx, int status, string json)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-store";
        await ctx.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(json), ctx.RequestAborted);
    }

    private static Task AgentError(HttpContext ctx, int status, string message) => Text(ctx, status, JsonSerializer.Serialize(new Dictionary<string, string> { ["error"] = message }));

    // ------------------------------------------------------------------ the agent

    /// <summary>Code for token (the old enrolment): the code is used once and valid for minutes; a few tries per address and in all, because it has only 50 bits.</summary>
    private static async Task Enroll(HttpContext ctx)
    {
        var hits = ctx.RequestServices.GetRequiredService<Hits>();
        var log = ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("AgentLink");
        if (ctx.Request.ContentLength is null or > 1024) { await AgentError(ctx, 413, "The request is too large."); return; }
        if (!hits.Allow("enroll:" + Ip(ctx), 10, Minute) || !hits.Allow("enroll:all", 60, Minute)) { await AgentError(ctx, 429, "Too many tries, please wait a moment."); return; }
        AgentEnrolAsk ask;
        try
        {
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
            string? Get(string n) => doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            ask = new AgentEnrolAsk(Get("code"), Get("version"), Get("platform"), Get("hostname"), Get("os"));
        }
        catch (JsonException) { await AgentError(ctx, 400, "The request is not valid."); return; }
        var result = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<RedeemAgentCode>(), ask, ctx.RequestAborted);
        if (!result.Ok) { await AgentError(ctx, 500, "The request could not be handled."); return; }
        if (result.Value.Refusal is { } no)
        {
            log.LogWarning("Agent enrolment refused (unknown or expired code) from {Ip}", Ip(ctx));
            await AgentError(ctx, no.Status, no.Message);
            return;
        }
        var done = result.Value.Value!;
        log.LogInformation("Agent enrolled: host {Host}", done.HostId);
        await Text(ctx, 200, JsonSerializer.Serialize(new Dictionary<string, object> { ["token"] = done.Token, ["host"] = done.HostId, ["role"] = done.Role }));
    }

    /// <summary>The lasting link of the agent: the token in the header <c>Authorization: Bearer</c>, never in the address (addresses land in logs).</summary>
    private static async Task Link(HttpContext ctx)
    {
        var log = ctx.RequestServices.GetRequiredService<ILoggerFactory>().CreateLogger("AgentLink");
        if (!ctx.WebSockets.IsWebSocketRequest) { await AgentError(ctx, 400, "A WebSocket is expected."); return; }
        if (!ctx.RequestServices.GetRequiredService<Hits>().Allow("agent-link:" + Ip(ctx), 30, Minute)) { await AgentError(ctx, 429, "Too many connection tries."); return; }
        var scope = Scope(ctx);
        var found = await scope.Run(ctx.RequestServices.GetRequiredService<FindAgent>(), new AgentTokenAsk(AgentCredentials.FromHeader(ctx.Request.Headers.Authorization)), ctx.RequestAborted);
        await scope.Sql.ReleaseAsync();          // the request lasts for hours: its read connection goes back to the pool now
        if (!found.Ok || found.Value.Refusal is not null)
        {
            log.LogWarning("Agent link refused (unknown or removed token) from {Ip}", Ip(ctx));
            await AgentError(ctx, 401, "Not signed in.");
            return;
        }
        var agent = found.Value.Value!;
        var links = ctx.RequestServices.GetRequiredService<AgentLinks>();
        var updater = ctx.RequestServices.GetRequiredService<AgentUpdater>();
        var scopes = ctx.RequestServices.GetRequiredService<IServiceScopeFactory>();
        var touch = ctx.RequestServices.GetRequiredService<TouchAgent>();
        var still = ctx.RequestServices.GetRequiredService<StillAgent>();
        var ask = new AgentStillAsk(AgentCredentials.FromHeader(ctx.Request.Headers.Authorization), agent.HostId, agent.UserId, agent.Role);
        using var ws = await ctx.WebSockets.AcceptWebSocketAsync();
        await links.RunAsync(ws, agent.HostId, agent.UserId, agent.Role, agent.Legacy, ctx.RequestServices.GetRequiredService<AppInfo>().Version, async info =>
        {
            await using var s = scopes.CreateAsyncScope();          // a run of its own: the request's scope is not for use from a link that runs for hours
            await s.ServiceProvider.GetRequiredService<RequestScope>().Run(touch, new AgentTouchAsk(agent.UserId, agent.HostId, agent.Role, info), CancellationToken.None);
        }, ctx.RequestAborted, link => updater.OnConnectedAsync(link, agent.AutoUpdate), async () =>
        {
            await using var s = scopes.CreateAsyncScope();
            var again = await s.ServiceProvider.GetRequiredService<RequestScope>().Run(still, ask, CancellationToken.None);
            return again.Ok && again.Value;
        });
    }

    /// <summary>The files the installer and the agent download (old <c>/agent-files/&lt;name&gt;</c>): only the names of <see cref="AgentRelease.Files"/>, their signatures and the sums file, nothing else of the folder.</summary>
    private static async Task File(HttpContext ctx)
    {
        var release = ctx.RequestServices.GetRequiredService<AgentRelease>();
        var name = (string)ctx.Request.RouteValues["name"]!;
        ctx.Response.Headers.CacheControl = "no-cache";
        if (name == AgentRelease.SumsName)
        {
            ctx.Response.ContentType = "text/plain; charset=utf-8";
            await ctx.Response.WriteAsync(release.Sums(), Encoding.UTF8, ctx.RequestAborted);
            return;
        }
        var path = Path.Combine(release.Directory, name);
        if (!AgentRelease.Serves(name) || !System.IO.File.Exists(path)) { ctx.Response.StatusCode = 404; return; }
        ctx.Response.ContentType = "text/plain; charset=utf-8";
        ctx.Response.Headers.ContentDisposition = $"attachment; filename=\"{name}\"";
        await ctx.Response.SendFileAsync(path, ctx.RequestAborted);
    }

    // ------------------------------------------------------------------ the door for apps

    private static async Task ListForApp(HttpContext ctx)
    {
        var sub = ctx.Request.Headers[PersonSubs.Header].ToString();
        var result = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<ReadHostsForApp>(), new HostsAsk(sub.Length > 0 ? sub : null, ConnectedApps.Current(ctx)?.Id ?? Guid.Empty), ctx.RequestAborted);
        if (!result.Ok) { await Refusal(ctx, new DoorRefusal(500, "failed", "The request could not be handled.")); return; }
        if (result.Value.Refusal is { } no) { await Refusal(ctx, no); return; }
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteStartArray("hosts");
            foreach (var h in result.Value.Value!.Hosts)
            {
                w.WriteStartObject();
                w.WriteString("id", h.Id); w.WriteString("name", h.Name); w.WriteString("hostname", h.Hostname); w.WriteString("os", h.Os);
                if (h.Agent is not { } a) w.WriteNull("agent");
                else
                {
                    w.WriteStartObject("agent");
                    w.WriteBoolean("online", a.Online); w.WriteString("version", a.Version); w.WriteString("platform", a.Platform); w.WriteString("kind", a.Kind);
                    w.WriteStartArray("caps"); foreach (var cap in a.Caps) w.WriteStringValue(cap); w.WriteEndArray();
                    if (a.LastSeen is { } seen) w.WriteString("lastSeen", seen.ToString("O")); else w.WriteNull("lastSeen");
                    w.WriteEndObject();
                }
                w.WriteEndObject();
            }
            w.WriteEndArray();
            w.WriteEndObject();
        }
        await Text(ctx, 200, Encoding.UTF8.GetString(ms.ToArray()));
    }

    // ------------------------------------------------------------------ the agent door for apps (decision 57)

    private static readonly DoorRefusal BadRequest = new(400, "bad_request", "The body must be a JSON object: {\"method\", \"path\", \"body\"?, \"timeout\"?}.");

    /// <summary>Reads the envelope, asks who owns the machine, forwards. Path and body are not looked at here: the rules of their shape are <see cref="AgentForwardRules"/>, applied by the service.</summary>
    private static async Task Forward(HttpContext ctx)
    {
        ForwardAsk ask;
        try
        {
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) { await Refusal(ctx, BadRequest); return; }
            string? Str(string n) => root.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            string? body = root.TryGetProperty("body", out var b) && b.ValueKind != JsonValueKind.Null ? b.GetRawText() : null;
            int? timeout = root.TryGetProperty("timeout", out var t) ? (t.ValueKind == JsonValueKind.Number && t.TryGetInt32(out var n) ? n : 0) : null;          // a timeout that is no whole number is out of range
            var sub = ctx.Request.Headers[PersonSubs.Header].ToString();
            var app = ConnectedApps.Current(ctx);
            Guid.TryParse((string?)ctx.Request.RouteValues["hostId"], out var host);
            ask = new ForwardAsk(sub.Length > 0 ? sub : null, host, app?.Id ?? Guid.Empty, Str("method"), Str("path"), body, timeout);
        }
        catch (JsonException) { await Refusal(ctx, BadRequest); return; }
        var scope = Scope(ctx);
        var target = await scope.Run(ctx.RequestServices.GetRequiredService<ResolveForwardTarget>(), ask, ctx.RequestAborted);
        await scope.Sql.ReleaseAsync();          // the agent may take two minutes: no connection is held meanwhile
        if (!target.Ok) { await Refusal(ctx, new DoorRefusal(500, "failed", "The request could not be handled.")); return; }
        if (target.Value.Refusal is { } no) { await Refusal(ctx, no); return; }
        var sent = await scope.Run(ctx.RequestServices.GetRequiredService<ForwardAgentRequest>(), new ForwardRun(ask, target.Value.Value!.UserId, target.Value.Value!.Roles), ctx.RequestAborted);
        if (!sent.Ok) { await Refusal(ctx, new DoorRefusal(500, "failed", "The request could not be handled.")); return; }
        if (sent.Value.Refusal is { } refused) { await Refusal(ctx, refused); return; }
        var reply = sent.Value.Value!;
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteNumber("status", reply.Status);
            w.WritePropertyName("body");
            w.WriteRawValue(reply.Json);
            w.WriteEndObject();
        }
        await Text(ctx, 200, Encoding.UTF8.GetString(ms.ToArray()));
    }

    private static Task Refusal(HttpContext ctx, DoorRefusal f)
    {
        if (f.RetryAfter is { } s) ctx.Response.Headers.RetryAfter = s.ToString();
        return Text(ctx, f.Status, JsonSerializer.Serialize(new Dictionary<string, object> { ["error"] = new Dictionary<string, string> { ["code"] = f.Code, ["message"] = f.Message } }));
    }
}
