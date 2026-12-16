using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Service;
using JulOS.Hosts;
using JulOS.Links;
using Microsoft.AspNetCore.Http.Features;

namespace JulOS.Errors;

/// <summary>
/// <c>POST /api/apps/errors</c> (decision 132): the door the apps of the family send their own error reports to. An own door under <see cref="Base.Web.ApiDoor"/> (SEC-07, no cookie, no Origin): the bearer is the connect key of a LIVE link that holds the right <c>report</c>
/// (<c>ConnectedApps.PassAsync</c>: a wrong key, a key without the right or a revoked one is a 401, and the wrong keys are counted and limited by the base), the body is at most <see cref="ErrorPaths.BodyCap"/> (413 over it). One link may call
/// <see cref="ErrorPaths.CallsPerHour"/> times an hour (429 with <c>Retry-After</c>, counted for every call that passed the key). The body is <c>{"reports":[...]}</c>; <see cref="TakeAppErrors"/> checks the reports one by one. The answer is 202
/// <c>{"taken","dropped"}</c>; errors have the form <c>{"error":{"code","message"}}</c>. Nothing about the caller is kept: no address, no person.
/// </summary>
internal static class ErrorDoors
{
    public static ValueTask<bool> Check(HttpContext ctx) => ctx.RequestServices.GetRequiredService<ConnectedApps>().PassAsync(ctx, LinkRules.Report);

    /// <summary>The refusals of the guard itself (a key that does not pass, a body over the cap) in the form of this door.</summary>
    public static Task Refuse(HttpContext ctx, Error e) => e.Status switch
    {
        401 => Fail(ctx, 401, "unauthorized", "The key is not valid."),
        413 => TooLarge(ctx),
        var status => Fail(ctx, status, e.Code, e.Message),
    };

    /// <summary>The guard refuses a body over the cap by its declared length before the check ran: the key is checked here and a good one counts toward the limit of calls like any other call (a 413 costs the sender a call).</summary>
    private static async Task TooLarge(HttpContext ctx)
    {
        if (await Check(ctx) && ConnectedApps.Current(ctx) is { } app) Count(ctx, app);
        await Fail(ctx, 413, "request_too_large", "The request is too large.");
    }

    private static bool Count(HttpContext ctx, ConnectedApp app) => ctx.RequestServices.GetRequiredService<Hits>().Allow("errors-app:" + app.Id.ToString("N"), ErrorPaths.CallsPerHour, ErrorPaths.Hour);

    public static void MapErrorDoors(this IEndpointRouteBuilder app) => app.MapPost(ErrorPaths.Path, ctx => Handle(ctx)).ExcludeFromDescription();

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

    /// <summary>The list <c>reports</c> of the body (each report as a detached element), or null: no JSON object, no list. A body over the cap throws a <see cref="BadHttpRequestException"/> the caller answers with 413.</summary>
    private static async Task<IReadOnlyList<JsonElement>?> ReadAsync(HttpContext ctx)
    {
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = ErrorPaths.BodyCap;
        try
        {
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object || !root.TryGetProperty("reports", out var list) || list.ValueKind != JsonValueKind.Array) return null;
            return [.. list.EnumerateArray().Select(e => e.Clone())];
        }
        catch (JsonException) { return null; }
    }

    private static async Task Handle(HttpContext ctx)
    {
        var app = ConnectedApps.Current(ctx)!;
        if (!Count(ctx, app))
        {
            await Fail(ctx, 429, "rate_limited", $"More than {ErrorPaths.CallsPerHour} calls an hour.", 60);
            return;
        }
        IReadOnlyList<JsonElement>? reports;
        try { reports = await ReadAsync(ctx); }
        catch (BadHttpRequestException) { await Fail(ctx, 413, "request_too_large", "The request is too large."); return; }
        if (reports is null) { await Fail(ctx, 400, "bad_request", "The body must be a JSON object with a list reports."); return; }
        var result = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<TakeAppErrors>(), new ErrorsTake(app.Id, reports), ctx.RequestAborted);
        if (!result.Ok) { await Fail(ctx, 500, "failed", "The request could not be handled."); return; }
        if (result.Value.Refusal is { } no) { await Fail(ctx, no.Status, no.Code, no.Message, no.RetryAfter); return; }
        var done = result.Value.Value!;
        await Json(ctx, 202, w => { w.WriteNumber("taken", done.Taken); w.WriteNumber("dropped", done.Dropped); });
    }
}
