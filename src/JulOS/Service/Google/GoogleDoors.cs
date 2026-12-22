using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Service;
using JulOS.Hosts;
using JulOS.Links;
using JulOS.Tools;

namespace JulOS.Google;

/// <summary>
/// <c>GET /api/apps/v1/google-client</c> (decision 144): the door a linked app fetches the ONE Google client of JulOS from; <c>POST /api/apps/v1/google-return</c> (decision 145) is its sister, checked the same way. Each an own door under <see cref="Base.Web.ApiDoor"/> (SEC-07, no cookie, no Origin): the bearer is the connect key of a LIVE link
/// that holds the STRONG right <see cref="LinkRules.Google"/> (<c>ConnectedApps.PassAsync</c>: the wrong keys are counted and limited by the base). No key, a wrong one or a revoked one is <c>401 unauthorized</c>; a live key without the right passes
/// the guard and is answered <c>403 forbidden</c> here (the guard knows only "no", and its refusal is always a 401). The answer is <c>200 {"clientId","clientSecret","version"}</c> with <c>Cache-Control: no-store</c>, or <c>404 not_set</c>;
/// one link may be answered <see cref="GooglePaths.CallsPerHour"/> times an hour (<c>429</c> with <c>Retry-After</c>, as the error door). The secret is written into the one answer that holds it: no log, no history line, no cache.
/// </summary>
internal static class GoogleDoors
{
    private const string NoRight = "julos.google.no-right";

    /// <summary>The probes of a key that did not pass (is it a live key at all?) one address may make in a minute: the base's limit of wrong keys already held back what a lock refuses, this one keeps the lookup below from being a way round it.</summary>
    private const int ProbesPerMinute = 30;

    public static async ValueTask<bool> Check(HttpContext ctx)
    {
        var apps = ctx.RequestServices.GetRequiredService<ConnectedApps>();
        if (await apps.PassAsync(ctx, LinkRules.Google)) return true;
        // a live key that lacks the right is told so (403): it is a key the owner's JulOS gave, so nothing is given away to it that it did not have
        var hits = ctx.RequestServices.GetRequiredService<Hits>();
        if (ConnectedApps.BearerOf(ctx.Request) is not { } bearer || !hits.Allow(ConnectedApps.LimitKey(ctx, "google-probe"), ProbesPerMinute, TimeSpan.FromMinutes(1))) return false;
        if (await apps.FindAsync(bearer, ctx.RequestAborted) is null) return false;
        ctx.Items[NoRight] = true;
        return true;
    }

    /// <summary>The refusals of the guard itself (a key that does not pass) in the form of this door.</summary>
    public static Task Refuse(HttpContext ctx, Error e) => e.Status switch
    {
        401 => Fail(ctx, 401, "unauthorized", "The key is not valid."),
        var status => Fail(ctx, status, e.Code, e.Message),
    };

    public static void MapGoogleDoors(this IEndpointRouteBuilder app)
    {
        app.MapGet(GooglePaths.Path, ctx => Handle(ctx)).ExcludeFromDescription();
        app.MapPost(GooglePaths.ReturnPath, ctx => Register(ctx)).ExcludeFromDescription();
    }

    private static async Task Json(HttpContext ctx, int status, Action<Utf8JsonWriter> write, int? retryAfter = null)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) { w.WriteStartObject(); write(w); w.WriteEndObject(); }
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-store";
        if (retryAfter is { } s) ctx.Response.Headers.RetryAfter = s.ToString();
        await ctx.Response.Body.WriteAsync(ms.ToArray(), ctx.RequestAborted);
    }

    private static Task Fail(HttpContext ctx, int status, string code, string message, int? retryAfter = null) =>
        Json(ctx, status, w => { w.WriteStartObject("error"); w.WriteString("code", code); w.WriteString("message", message); w.WriteEndObject(); }, retryAfter);

    private static RequestScope Scope(HttpContext ctx)
    {
        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        scope.SetClient(ctx.RequestServices.GetRequiredService<IClientReader>().Read(ctx));
        return scope;
    }

    private static async Task Handle(HttpContext ctx)
    {
        if (ctx.Items.ContainsKey(NoRight) || ConnectedApps.Current(ctx) is not { } app)
        {
            await Fail(ctx, 403, "forbidden", "This key does not hold the right google.");
            return;
        }
        if (!ctx.RequestServices.GetRequiredService<Hits>().Allow("google-client:" + app.Id.ToString("N"), GooglePaths.CallsPerHour, GooglePaths.Hour))
        {
            await Fail(ctx, 429, "rate_limited", $"More than {GooglePaths.CallsPerHour} calls an hour.", 60);
            return;
        }
        var result = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<ReadGoogleForApp>(), new GoogleAsk(app.Id), ctx.RequestAborted);
        if (!result.Ok) { await Fail(ctx, 500, "failed", "The request could not be handled."); return; }
        if (result.Value.Refusal is { } no) { await Fail(ctx, no.Status, no.Code, no.Message, no.RetryAfter); return; }
        var done = result.Value.Value!;
        await Json(ctx, 200, w => { w.WriteString("clientId", done.ClientId); w.WriteString("clientSecret", done.ClientSecret); w.WriteNumber("version", done.Version); });
    }

    private static async Task Register(HttpContext ctx)
    {
        if (ctx.Items.ContainsKey(NoRight) || ConnectedApps.Current(ctx) is not { } app)
        {
            await Fail(ctx, 403, "forbidden", "This key does not hold the right google.");
            return;
        }
        if (!ctx.RequestServices.GetRequiredService<Hits>().Allow("google-return:" + app.Id.ToString("N"), GooglePaths.StartsPerHour, GooglePaths.Hour, out var wait))
        {
            await Fail(ctx, 429, "rate_limited", $"More than {GooglePaths.StartsPerHour} starts an hour.", wait);
            return;
        }
        using var body = new MemoryStream();
        try { await ctx.Request.Body.CopyToAsync(body, ctx.RequestAborted); }
        catch (BadHttpRequestException) { await Fail(ctx, 413, "request_too_large", "The request is too large."); return; }
        if (GoogleRules.StartBody(body.ToArray()) is not { } start) { await Fail(ctx, 400, "invalid", "The body is a JSON object with the two texts origin and state."); return; }
        var result = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<RegisterGoogleReturn>(), new GoogleStartAsk(app.Id, start.Origin, start.StateHash), ctx.RequestAborted);
        if (!result.Ok) { await Fail(ctx, 500, "failed", "The request could not be handled."); return; }
        if (result.Value.Refusal is { } no) { await Fail(ctx, no.Status, no.Code, no.Message, no.RetryAfter); return; }
        var done = result.Value.Value!;
        await Json(ctx, 200, w => { w.WriteString("redirectUri", done.RedirectUri); w.WriteNumber("expiresIn", done.ExpiresIn); });
    }
}
