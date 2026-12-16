using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Service;
using JulOS.Links;
using JulOS.Tools;
using Microsoft.AspNetCore.Http.Features;

namespace JulOS.Store;

/// <summary>
/// The own door of the docker app's MCP tools (<see cref="StorePaths"/>, decision 119): <c>POST /api/store/v1/link-code</c> and <c>GET /api/store/v1/link-state</c> (and, decision 129, <c>POST</c> and <c>DELETE /api/store/v1/oidc-client</c> for foreign apps), under <see cref="Base.Web.ApiDoor"/> (SEC-07, no cookie, no Origin). The check: the bearer is the connect key of a LIVE link that holds
/// the right <see cref="LinkRules.Install"/> (<c>ConnectedApps.PassAsync</c>: wrong keys are counted and limited by the base) and whose address is the setting <c>store.dockerapp_origin</c> right now; anything else is 401 <c>unauthorized</c>. The door reads the body (at most 2 KB) and writes
/// the answer; the rules are <see cref="IssueDoorCode"/> and <see cref="ReadLinkState"/>. Errors have the form <c>{"error":{"code","message"}}</c>. The code is written into the one answer that holds it and into nothing else: no log, no history line.
/// </summary>
internal static class StoreDoors
{
    public static async ValueTask<bool> Check(HttpContext ctx)
    {
        var sp = ctx.RequestServices;
        if (!await sp.GetRequiredService<ConnectedApps>().PassAsync(ctx, LinkRules.Install)) return false;
        return LinkRules.InstallAllowed(ConnectedApps.Current(ctx)!.Origin, (await sp.GetRequiredService<StoreSettings>().ReadAsync(ctx.RequestAborted)).DockerOrigin);
    }

    /// <summary>The refusals of the guard itself (a key that does not pass, a body over the cap) in the form of this door.</summary>
    public static Task Refuse(HttpContext ctx, Error e) => Fail(ctx, e.Status switch
    {
        401 => new DoorRefusal(401, "unauthorized", "The key is not valid."),
        413 => new DoorRefusal(413, "request_too_large", "The request is too large."),
        var status => new DoorRefusal(status, e.Code, e.Message),
    });

    public static void MapStoreDoors(this IEndpointRouteBuilder app)
    {
        app.MapPost(StorePaths.LinkCode, ctx => LinkCode(ctx)).ExcludeFromDescription();
        app.MapGet(StorePaths.LinkState, ctx => LinkState(ctx)).ExcludeFromDescription();
        app.MapPost(StorePaths.OidcClient, ctx => MakeClient(ctx)).ExcludeFromDescription();
        app.MapDelete(StorePaths.OidcClient, ctx => DropClient(ctx)).ExcludeFromDescription();
    }

    private static async Task Write(HttpContext ctx, int status, Action<Utf8JsonWriter> body)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) { w.WriteStartObject(); body(w); w.WriteEndObject(); }
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-store";
        await ctx.Response.WriteAsync(Encoding.UTF8.GetString(ms.ToArray()), Encoding.UTF8);
    }

    private static Task Fail(HttpContext ctx, DoorRefusal f)
    {
        if (f.RetryAfter is { } s) ctx.Response.Headers.RetryAfter = s.ToString();
        return Write(ctx, f.Status, w => { w.WriteStartObject("error"); w.WriteString("code", f.Code); w.WriteString("message", f.Message); w.WriteEndObject(); });
    }

    private static RequestScope Scope(HttpContext ctx)
    {
        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        scope.SetClient(ctx.RequestServices.GetRequiredService<IClientReader>().Read(ctx));
        return scope;
    }

    /// <summary>The body as a JSON object (at most 2 KB), or the refusal: no body or no object is <c>bad_request</c>, a body over the cap <c>request_too_large</c>. The caller disposes the document.</summary>
    private static async Task<(JsonDocument? Doc, DoorRefusal? Refusal)> ObjectAsync(HttpContext ctx)
    {
        var bad = new DoorRefusal(400, "bad_request", "The body is missing or not a JSON object.");
        var large = new DoorRefusal(413, "request_too_large", "The request is too large.");
        if (ctx.Request.ContentLength is { } len && len > StorePaths.BodyCap) return (null, large);
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = StorePaths.BodyCap;
        try
        {
            using var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms, ctx.RequestAborted);
            if (ms.Length > StorePaths.BodyCap) return (null, large);
            if (ms.Length == 0) return (null, bad);
            var doc = JsonDocument.Parse(ms.ToArray());
            if (doc.RootElement.ValueKind == JsonValueKind.Object) return (doc, null);
            doc.Dispose();
            return (null, bad);
        }
        catch (JsonException) { return (null, bad); }
        catch (BadHttpRequestException) { return (null, large); }
    }

    private static string? Text(JsonElement root, string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;

    /// <summary>The body of a code: its texts <c>app</c>, <c>origin</c> and <c>label</c> (null when missing; a <c>label</c> that is no text is an empty one, which the service refuses).</summary>
    private static async Task<(DoorCodeAsk? Ask, DoorRefusal? Refusal)> ReadAsync(HttpContext ctx)
    {
        var (doc, refusal) = await ObjectAsync(ctx);
        if (doc is null) return (null, refusal);
        using (doc)
        {
            var root = doc.RootElement;
            var label = root.TryGetProperty("label", out var l) && l.ValueKind != JsonValueKind.Null ? (l.ValueKind == JsonValueKind.String ? l.GetString() : "") : null;
            return (new DoorCodeAsk(ConnectedApps.Current(ctx)!.Id, Text(root, "app"), Text(root, "origin"), label), null);
        }
    }

    /// <summary>
    /// The body of a foreign client: <c>app</c>, <c>origin</c> and the three paths. A path that is missing or <c>null</c> is the default; any other value that is no text is an impossible path (a one-character text the service refuses), never a default. <c>rotate</c> is true only for the JSON <c>true</c>.
    /// </summary>
    private static async Task<(ForeignAsk? Ask, DoorRefusal? Refusal)> ReadClientAsync(HttpContext ctx)
    {
        var (doc, refusal) = await ObjectAsync(ctx);
        if (doc is null) return (null, refusal);
        using (doc)
        {
            var root = doc.RootElement;
            string? Path(string name) => !root.TryGetProperty(name, out var v) || v.ValueKind == JsonValueKind.Null ? null : v.ValueKind == JsonValueKind.String ? v.GetString() : "?";
            return (new ForeignAsk(ConnectedApps.Current(ctx)!.Id, Text(root, "app"), Text(root, "origin"), Path("callback"), Path("signedOut"), Path("backchannel"), root.TryGetProperty("rotate", out var r) && r.ValueKind == JsonValueKind.True), null);
        }
    }

    private static async Task LinkCode(HttpContext ctx)
    {
        var (ask, refused) = await ReadAsync(ctx);
        if (refused is not null) { await Fail(ctx, refused); return; }
        var result = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<IssueDoorCode>(), ask!, ctx.RequestAborted);
        if (!result.Ok) { await Fail(ctx, new DoorRefusal(500, "failed", "The request could not be handled.")); return; }
        if (result.Value.Refusal is { } no) { await Fail(ctx, no); return; }
        var done = result.Value.Value!;
        await Write(ctx, 200, w =>
        {
            w.WriteString("hub", done.Hub);
            w.WriteString("code", done.Code);
            if (done.Inner is { } inner) w.WriteString("inner", inner); else w.WriteNull("inner");
            w.WriteStartArray("pending");
            foreach (var p in done.Pending) w.WriteStringValue(p);
            w.WriteEndArray();
        });
    }

    private static async Task LinkState(HttpContext ctx)
    {
        var result = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<ReadLinkState>(), new LinkStateAsk(ConnectedApps.Current(ctx)!.Id, ctx.Request.Query["origin"].ToString() is { Length: > 0 and <= 300 } o ? o : null), ctx.RequestAborted);
        if (!result.Ok) { await Fail(ctx, new DoorRefusal(500, "failed", "The request could not be handled.")); return; }
        if (result.Value.Refusal is { } no) { await Fail(ctx, no); return; }
        var state = result.Value.Value!;
        await Write(ctx, 200, w =>
        {
            w.WriteBoolean("linked", state.Linked);
            if (state.App is { } app) w.WriteString("app", app); else w.WriteNull("app");
            w.WriteStartArray("scopes");
            foreach (var s in state.Scopes) w.WriteStringValue(s);
            w.WriteEndArray();
        });
    }

    /// <summary>The client of a foreign app (decision 129): the answer holds the secret and the notify token once, and null for both on a repeat call.</summary>
    private static async Task MakeClient(HttpContext ctx)
    {
        var (read, refused) = await ReadClientAsync(ctx);
        // a wrong body goes to the service too: it counts as a call of the key (its limit), and the service answers the refusal
        var ask = read ?? new ForeignAsk(ConnectedApps.Current(ctx)!.Id, null, null, null, null, null, Bad: refused);
        ask = ask with { Look = await LookAsync(ctx, ask) };
        var result = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<IssueForeignClient>(), ask, ctx.RequestAborted);
        if (!result.Ok) { await Fail(ctx, new DoorRefusal(500, "failed", "The request could not be handled.")); return; }
        if (result.Value.Refusal is { } no) { await Fail(ctx, no); return; }
        var done = result.Value.Value!;
        await Write(ctx, 200, w =>
        {
            w.WriteString("authority", done.Authority);
            if (done.InternalUrl is { } inner) w.WriteString("internalUrl", inner); else w.WriteNull("internalUrl");
            w.WriteString("clientId", done.ClientId);
            if (done.ClientSecret is { } secret) w.WriteString("clientSecret", secret); else w.WriteNull("clientSecret");
            w.WriteString("notifyUrl", done.NotifyUrl);
            if (done.NotifyToken is { } token) w.WriteString("notifyToken", token); else w.WriteNull("notifyToken");
        });
    }

    /// <summary>
    /// The catalog of the docker app, asked BEFORE the service takes its lock and its transaction (a slow server holds neither). Only for a body whose app and origin have a shape; null otherwise (the service refuses it). The docker app that cannot be asked is <c>Failed</c>.
    /// </summary>
    private static async Task<ForeignLook?> LookAsync(HttpContext ctx, ForeignAsk ask)
    {
        if (ask.Bad is not null || StoreRules.ClientIdOf(ask.App) is not { } slug || StoreRules.AddressHost(ask.Origin) is null) return null;
        var sp = ctx.RequestServices;
        try
        {
            var config = await sp.GetRequiredService<StoreSettings>().ReadAsync(ctx.RequestAborted);
            if (config.Issuer is null) return null;
            var session = await sp.GetRequiredService<DockerAppClient>().OpenAsync(config, ctx.RequestAborted);
            return new ForeignLook((await session.AppsAsync(ctx.RequestAborted)).Apps.FirstOrDefault(a => a.Id == slug), false);
        }
        catch (DockerAppException) { return new ForeignLook(null, true); }
    }

    private static async Task DropClient(HttpContext ctx)
    {
        var app = ctx.Request.Query["app"].ToString() is { Length: > 0 and <= 100 } a ? a : null;
        var result = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<RemoveForeignClient>(), new ForeignRemoveAsk(ConnectedApps.Current(ctx)!.Id, app), ctx.RequestAborted);
        if (!result.Ok) { await Fail(ctx, new DoorRefusal(500, "failed", "The request could not be handled.")); return; }
        if (result.Value.Refusal is { } no) { await Fail(ctx, no); return; }
        await Write(ctx, 200, w => w.WriteBoolean("removed", result.Value.Value!.Removed));
    }
}
