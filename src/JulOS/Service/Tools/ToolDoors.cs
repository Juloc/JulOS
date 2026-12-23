using System.Collections.Concurrent;
using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web;
using Microsoft.AspNetCore.Http.Features;

namespace JulOS.Tools;

/// <summary>
/// The doors of the AI app's statements and approvals (<see cref="ToolPaths"/>, docs/TOOL-STATEMENTS.md of the old JulOS; decisions 22 to 27). They lie under the own door of the app (SEC-07, <see cref="Door"/> is its check): only the connect key of the AI app comes
/// in (scope <c>tools</c>, the key of the app whose address is the setting <see cref="ToolSettings.AiKey"/>), without a cookie. The doors only read the request and write the answer; every rule is a service of the area Door (<see cref="RequestToolStatement"/> and its
/// sisters), called through the request's scope, which runs it only behind the check. Wrong keys are counted and limited by the base (<c>ConnectedApps.CheckAsync</c> with the address). The JSON is written by hand (no reflection JSON), and the AI app reads the same shapes as of
/// the old JulOS: <c>{"error":{"code","message"}}</c> for a refusal.
/// </summary>
internal static class ToolDoors
{
    private static readonly ConcurrentDictionary<Guid, int> OpenWaits = new();

    /// <summary>The check of the door (<c>ApiDoor.Check</c>): the bearer is the connect key of the AI app, with the scope tools. Nothing of the request is read before it passes.</summary>
    public static async ValueTask<bool> Check(HttpContext ctx)
    {
        var sp = ctx.RequestServices;
        if (await sp.GetRequiredService<ToolSettings>().AiOriginAsync(ctx.RequestAborted) is not { } origin) return false;
        var address = sp.GetRequiredService<Base.Service.IClientReader>().Read(ctx).Address;
        var app = await sp.GetRequiredService<ConnectedApps>().CheckAsync(ConnectedApps.BearerOf(ctx.Request), ConnectScope.ToolsKey, ctx.RequestAborted, address);
        return app is not null && string.Equals(ConnectRules.OriginOf(app.Origin), origin, StringComparison.OrdinalIgnoreCase);
    }

    public static void MapToolDoors(this IEndpointRouteBuilder app)
    {
        app.MapPost(ToolPaths.Statement, ctx => Statement(ctx)).ExcludeFromDescription();
        app.MapPost(ToolPaths.Proposals, ctx => Propose(ctx)).ExcludeFromDescription();
        app.MapGet(ToolPaths.Proposal, ctx => State(ctx)).ExcludeFromDescription();
        app.MapPost(ToolPaths.ProposalEnd, ctx => Own(ctx, ctx.RequestServices.GetRequiredService<EndProposal>(), ToolRules.SmallBodyCap, true)).ExcludeFromDescription();
        app.MapPost(ToolPaths.ProposalGone, ctx => Own(ctx, ctx.RequestServices.GetRequiredService<MarkProposalGone>(), ToolRules.SmallBodyCap, false)).ExcludeFromDescription();
        app.MapPost(ToolPaths.ProposalValues, ctx => Values(ctx)).ExcludeFromDescription();
        app.MapPost(ToolPaths.ChatEnd, ctx => ChatEnd(ctx)).ExcludeFromDescription();
        app.MapGet(ToolPaths.Apps, ctx => Apps(ctx)).ExcludeFromDescription();
    }

    // ---- the pieces every door shares ----

    private static RequestScope Scope(HttpContext ctx)
    {
        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        scope.SetClient(ctx.RequestServices.GetRequiredService<Base.Service.IClientReader>().Read(ctx));
        return scope;
    }

    private static async Task Json(HttpContext ctx, int status, Action<Utf8JsonWriter> write)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) { w.WriteStartObject(); write(w); w.WriteEndObject(); }
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-store";
        await ctx.Response.WriteAsync(Encoding.UTF8.GetString(ms.ToArray()), Encoding.UTF8);
    }

    private static Task Fail(HttpContext ctx, DoorRefusal f)
    {
        if (f.RetryAfter is { } s) ctx.Response.Headers.RetryAfter = s.ToString();
        return Json(ctx, f.Status, w => { w.WriteStartObject("error"); w.WriteString("code", f.Code); w.WriteString("message", f.Message); w.WriteEndObject(); });
    }

    /// <summary>An error of a service as the door says it: the centre that cannot sign is 503 <c>signing_unavailable</c>; the check of the input is 400; anything else is a fault the caller cannot mend.</summary>
    private static Task Fail(HttpContext ctx, Error e) => Fail(ctx, e.Kind switch
    {
        ErrorKind.Unavailable => new(503, "signing_unavailable", "JulOS cannot sign statements now."),
        ErrorKind.Invalid => new(400, "bad_request", "The request is not valid."),
        ErrorKind.TooLarge => new(413, "request_too_large", "The request is too large."),
        _ => new DoorRefusal(500, "failed", "The request could not be handled."),
    });

    private static readonly DoorRefusal RateLimited = new(429, "rate_limited", "Too many requests, slow down.", 15);

    /// <summary>The AI app (its address from its key) and the client it names in the headers, or the refusal. The checks of the headers are the old ones: an id of the shape <see cref="ToolRules.IsClientId"/>, a name of 1 to 60 printable characters.</summary>
    private static async Task<(ToolCaller? Caller, DoorRefusal? Refusal)> CallerAsync(HttpContext ctx)
    {
        var sp = ctx.RequestServices;
        var app = await sp.GetRequiredService<ConnectedApps>().FindAsync(ConnectedApps.BearerOf(ctx.Request), ctx.RequestAborted);
        if (app is null) return (null, new DoorRefusal(401, "invalid_key", "The key is not valid."));          // the check of the door passed a moment ago: only a key revoked since can get here
        var clientId = ctx.Request.Headers[ToolRules.ClientHeader].ToString();
        var clientName = ToolRules.CleanClientName(ctx.Request.Headers[ToolRules.ClientNameHeader].ToString());
        if (!ToolRules.IsClientId(clientId)) return (null, new DoorRefusal(400, "bad_client", "X-Tool-Client is missing or invalid (1 to 64 characters: A-Z a-z 0-9 _ -)."));
        if (clientName is null) return (null, new DoorRefusal(400, "bad_client", "X-Tool-Client-Name is missing or invalid (1 to 60 printable characters)."));
        var limits = sp.GetRequiredService<RateLimit>();
        if (!limits.Allow("tool-key", app.Id.ToString("N"), ToolRules.PerKeyPerMinute, out _) || !limits.Allow("tool-client", app.Id.ToString("N") + ":" + clientId, ToolRules.PerClientPerMinute, out _)) return (null, RateLimited);
        return (new ToolCaller(app.Origin, clientId, clientName), null);
    }

    /// <summary>Reads a JSON object body with its own cap: a declared length over the cap is refused at once and the stream is limited too. An empty body is the empty object.</summary>
    private static async Task<(JsonElement? Body, DoorRefusal? Refusal)> ReadBodyAsync(HttpContext ctx, int cap, bool required)
    {
        if (ctx.Request.ContentLength is { } len && len > cap) return (null, new(413, "request_too_large", "The request is too large."));
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = cap;
        try
        {
            using var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms, ctx.RequestAborted);
            if (ms.Length > cap) return (null, new(413, "request_too_large", "The request is too large."));
            if (ms.Length == 0) return required ? (null, new(400, "bad_request", "The body is missing or not valid JSON.")) : (default(JsonElement), null);
            using var doc = JsonDocument.Parse(ms.ToArray());
            return doc.RootElement.ValueKind == JsonValueKind.Object ? (doc.RootElement.Clone(), null) : (null, new(400, "bad_request", "The body is missing or not valid JSON."));
        }
        catch (JsonException) { return (null, new(400, "bad_request", "The body is missing or not valid JSON.")); }
        catch (BadHttpRequestException) { return (null, new(413, "request_too_large", "The request is too large.")); }
    }

    private static string? Text(JsonElement? body, string name) => body is { ValueKind: JsonValueKind.Object } b && b.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
    private static Guid? GuidOf(JsonElement? body, string name) => Guid.TryParse(Text(body, name), out var g) ? g : null;
    private static bool? Bool(JsonElement? body, string name) => body is { ValueKind: JsonValueKind.Object } b && b.TryGetProperty(name, out var v) && v.ValueKind is JsonValueKind.True or JsonValueKind.False ? v.GetBoolean() : null;
    /// <summary>A mark that is there but no true or false: refused, never quietly read as "stays inside" (decision 147).</summary>
    private static bool BadGoesOut(JsonElement? body) => Raw(body, "goesOut") is { ValueKind: not (JsonValueKind.True or JsonValueKind.False or JsonValueKind.Null) };
    private static JsonElement? Raw(JsonElement? body, string name) => body is { ValueKind: JsonValueKind.Object } b && b.TryGetProperty(name, out var v) ? v : null;

    // ---- POST statement ----

    private static async Task Statement(HttpContext ctx)
    {
        var (caller, refused) = await CallerAsync(ctx);
        if (refused is not null) { await Fail(ctx, refused); return; }
        var (body, bad) = await ReadBodyAsync(ctx, ToolRules.BodyCap, true);
        if (bad is not null) { await Fail(ctx, bad); return; }
        if (BadGoesOut(body)) { await Fail(ctx, new DoorRefusal(400, "bad_request", "goesOut must be true or false.")); return; }
        var ask = new StatementAsk(caller!, GuidOf(body, "sub"), Text(body, "app"), Text(body, "kind"), Text(body, "tool"), Raw(body, "arguments"), Bool(body, "outside"), GuidOf(body, "proposal"), Text(body, "chat"), Bool(body, "goesOut"));
        var result = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<RequestToolStatement>(), ask, ctx.RequestAborted);
        if (!result.Ok) { await Fail(ctx, result.Error!); return; }
        if (result.Value.Refusal is { } no) { await Fail(ctx, no); return; }
        var s = result.Value.Value!;
        await Json(ctx, 200, w => { w.WriteString("statement", s.Statement); w.WriteString("mode", s.Mode); w.WriteString("expiresAt", s.ExpiresAt.ToString("O")); });
    }

    // ---- POST proposals ----

    /// <summary>The <c>card</c> object of a press: <c>id</c> and <c>confirmedAt</c> (an ISO 8601 time with its offset). Null when there is no object; a field that is not what it should be is null in it (the service refuses).</summary>
    private static CardAsk? CardOf(JsonElement? body)
    {
        if (Raw(body, "card") is not { ValueKind: JsonValueKind.Object } card) return null;
        var at = Text(card, "confirmedAt");
        DateTimeOffset? when = at is { Length: <= 40 } && DateTimeOffset.TryParse(at, System.Globalization.CultureInfo.InvariantCulture, System.Globalization.DateTimeStyles.AssumeUniversal | System.Globalization.DateTimeStyles.AdjustToUniversal, out var t) ? t : null;
        return new CardAsk(Text(card, "id"), when);
    }

    private static async Task Propose(HttpContext ctx)
    {
        var (caller, refused) = await CallerAsync(ctx);
        if (refused is not null) { await Fail(ctx, refused); return; }
        var (body, bad) = await ReadBodyAsync(ctx, ToolRules.BodyCap, true);
        if (bad is not null) { await Fail(ctx, bad); return; }
        if (BadGoesOut(body)) { await Fail(ctx, new DoorRefusal(400, "bad_request", "goesOut must be true or false.")); return; }
        var ask = new ProposeAsk(caller!, GuidOf(body, "sub"), Text(body, "app"), Text(body, "kind"), Text(body, "tool"), Text(body, "title"), Text(body, "danger"), Raw(body, "arguments"), Text(body, "preview"), Text(body, "reason"), Text(body, "chat"), CardOf(body), Bool(body, "goesOut") == true);
        var result = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<ProposeToolCall>(), ask, ctx.RequestAborted);
        if (!result.Ok) { await Fail(ctx, result.Error!); return; }
        if (result.Value.Refusal is { } no) { await Fail(ctx, no); return; }
        var p = result.Value.Value!;
        // the person is told after the commit, by the notice service (step 5b); what it does with quiet hours and limits is the base notifier's, so the answer says nothing about it (TOOLS-09: the field "notified" was always "none")
        await ctx.RequestServices.GetRequiredService<JulOS.Notify.ApprovalNotices>().SendAsync(p, ctx.RequestAborted);
        await Json(ctx, p.Created ? 201 : 200, w => { w.WriteString("proposal", p.Proposal.ToString()); w.WriteString("state", p.State); });
    }

    // ---- the routes of one request (own client only) ----

    private static async Task Own(HttpContext ctx, Service<ProposalAsk, DoorAnswer<ProposalEnded>> service, int cap, bool needsCode)
    {
        var (caller, refused) = await CallerAsync(ctx);
        if (refused is not null) { await Fail(ctx, refused); return; }
        var (body, bad) = await ReadBodyAsync(ctx, cap, needsCode);
        if (bad is not null) { await Fail(ctx, bad); return; }
        var result = await Scope(ctx).Run(service, new ProposalAsk(caller!, Guid.Parse((string)ctx.GetRouteValue("id")!), 0, Text(body, "code")), ctx.RequestAborted);
        if (!result.Ok) { await Fail(ctx, result.Error!); return; }
        if (result.Value.Refusal is { } no) { await Fail(ctx, no); return; }
        ctx.Response.StatusCode = 204;          // a second end is a no-op: the first counts
    }

    /// <summary>The chat ended: its grants of this client end. 204 also when nothing matched; a chat that is not a chat id (1 to 64 characters) is 400 <c>bad_chat</c>.</summary>
    private static async Task ChatEnd(HttpContext ctx)
    {
        var (caller, refused) = await CallerAsync(ctx);
        if (refused is not null) { await Fail(ctx, refused); return; }
        var (body, bad) = await ReadBodyAsync(ctx, ToolRules.SmallBodyCap, true);
        if (bad is not null) { await Fail(ctx, bad); return; }
        var result = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<EndChatByAi>(), new ChatEndAsk(caller!, Text(body, "chat")), ctx.RequestAborted);
        if (!result.Ok) { await (result.Error!.Kind == ErrorKind.Invalid ? Fail(ctx, new DoorRefusal(400, "bad_chat", result.Error.Message)) : Fail(ctx, result.Error!)); return; }
        ctx.Response.StatusCode = 204;
    }

    /// <summary>The apps the AI app may name: <c>{"apps":[{"app","name","origin"}]}</c>, at most <see cref="ListToolApps.Max"/>, by name. The key is the AI app's (<see cref="Check"/>); no client headers are needed, the list is the same for every client.</summary>
    private static async Task Apps(HttpContext ctx)
    {
        var result = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<ListToolApps>(), new None(), ctx.RequestAborted);
        if (!result.Ok) { await Fail(ctx, result.Error!); return; }
        await Json(ctx, 200, w =>
        {
            w.WriteStartArray("apps");
            foreach (var a in result.Value.Apps) { w.WriteStartObject(); w.WriteString("app", a.App); w.WriteString("name", a.Name); w.WriteString("origin", a.Origin); w.WriteEndObject(); }
            w.WriteEndArray();
        });
    }

    private static async Task Values(HttpContext ctx)
    {
        var (caller, refused) = await CallerAsync(ctx);
        if (refused is not null) { await Fail(ctx, refused); return; }
        var (_, bad) = await ReadBodyAsync(ctx, ToolRules.SmallBodyCap, false);
        if (bad is not null) { await Fail(ctx, bad); return; }
        var result = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<TakeProposalValues>(), new ProposalAsk(caller!, Guid.Parse((string)ctx.GetRouteValue("id")!)), ctx.RequestAborted);
        if (!result.Ok) { await Fail(ctx, result.Error!); return; }
        if (result.Value.Refusal is { } no) { await Fail(ctx, no); return; }
        var v = result.Value.Value!;
        using var doc = JsonDocument.Parse(v.Arguments);
        await Json(ctx, 200, w => { w.WriteString("tool", v.Tool); w.WritePropertyName("arguments"); doc.RootElement.WriteTo(w); });
    }

    private static async Task State(HttpContext ctx)
    {
        var (caller, refused) = await CallerAsync(ctx);
        if (refused is not null) { await Fail(ctx, refused); return; }
        var wait = int.TryParse(ctx.Request.Query["wait"], out var w0) ? Math.Clamp(w0, 0, ToolRules.MaxWaitSeconds) : 0;
        var key = Guid.Empty;
        if (wait > 0)
        {
            // never more than 20 open waits per key
            key = (await ctx.RequestServices.GetRequiredService<ConnectedApps>().FindAsync(ConnectedApps.BearerOf(ctx.Request), ctx.RequestAborted))?.Id ?? Guid.Empty;
            if (OpenWaits.AddOrUpdate(key, 1, (_, n) => n + 1) > ToolRules.MaxOpenWaitsPerKey) { OpenWaits.AddOrUpdate(key, 0, (_, n) => n - 1); await Fail(ctx, new DoorRefusal(429, "too_many_waits", "Too many open waits.", 5)); return; }
        }
        try
        {
            var result = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<WaitProposalState>(), new ProposalAsk(caller!, Guid.Parse((string)ctx.GetRouteValue("id")!), wait), ctx.RequestAborted);
            if (!result.Ok) { await Fail(ctx, result.Error!); return; }
            if (result.Value.Refusal is { } no) { await Fail(ctx, no); return; }
            var s = result.Value.Value!;
            await Json(ctx, 200, w =>
            {
                w.WriteString("state", s.State); w.WriteBoolean("gone", s.Gone);
                if (s.DecidedAt is { } d) w.WriteString("decidedAt", d.ToString("O"));
                if (s.UsableUntil is { } u) w.WriteString("usableUntil", u.ToString("O"));
                if (s.ResultCode is { } code) w.WriteString("resultCode", code);
            });
        }
        catch (OperationCanceledException) { }
        finally { if (wait > 0) OpenWaits.AddOrUpdate(key, 0, (_, n) => Math.Max(0, n - 1)); }
    }
}
