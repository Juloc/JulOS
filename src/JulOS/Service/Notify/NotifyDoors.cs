using System.Text.Json;
using Base.Accounts;
using Base.Service;
using Base.Web;
using JulOS.Links;
using JulOS.Tools;
using Microsoft.AspNetCore.Http.Features;

namespace JulOS.Notify;

/// <summary>
/// <c>POST /api/apps/notify</c> (CONTRACT-04, decision 65): the door the outbox of every connected app calls. An own door under <see cref="ApiDoor"/> (SEC-07): the bearer is the connect key of an app that holds the right <c>notify</c> (<c>ConnectedApps.PassAsync</c>: a wrong key or one
/// without the right is a 401 and the wrong keys are counted and limited by the base), the body is at most 8 KB. The door reads the body, the shape is <see cref="HubMessage.Problem"/> (the contract's limits), who it may reach is <see cref="ResolveNotice"/> and the delivery is
/// <see cref="NoticeDelivery"/>. The answer is <c>{"results":[{"person","delivered"}],"dropped"?}</c> as the flusher reads it.
/// </summary>
internal static class NotifyDoors
{
    /// <summary>The door of the apps of the family asks the connect key with the right <c>notify</c>; the door of a foreign app (<see cref="NotifyPaths.Foreign"/>, decision 129), which lies under the same prefix, asks the notify token of its client (<see cref="ForeignNotifyCheck"/>).</summary>
    public static ValueTask<bool> Check(HttpContext ctx) => IsForeign(ctx.Request.Path)
        ? ctx.RequestServices.GetRequiredService<ForeignNotifyCheck>().PassAsync(ctx)
        : ctx.RequestServices.GetRequiredService<ConnectedApps>().PassAsync(ctx, LinkRules.Notify);

    private static bool IsForeign(PathString path) => string.Equals(path.Value?.TrimEnd('/'), NotifyPaths.Foreign, StringComparison.OrdinalIgnoreCase);

    public static void MapNotifyDoors(this IEndpointRouteBuilder app) => app.MapPost(NotifyPaths.Path, ctx => Handle(ctx)).ExcludeFromDescription();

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

    private static async Task<HubMessage?> ReadAsync(HttpContext ctx)
    {
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = NotifyPaths.BodyCap;
        try
        {
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
            var root = doc.RootElement;
            if (root.ValueKind != JsonValueKind.Object) return null;
            static string? Str(JsonElement e, string n) => e.ValueKind == JsonValueKind.Object && e.TryGetProperty(n, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
            var audience = root.TryGetProperty("audience", out var a) ? a : default;
            // a missing field is an empty one: the message's own check names it
            return new HubMessage(Str(root, "kind") ?? "", Str(root, "title") ?? "", Str(root, "body") ?? "", new HubAudience(Str(audience, "person"), Str(audience, "role")), Str(root, "href"), Str(root, "dedupe") is { Length: > 0 } d ? d : null);
        }
        catch (Exception e) when (e is JsonException or BadHttpRequestException) { return null; }
    }

    private static async Task Handle(HttpContext ctx)
    {
        var message = await ReadAsync(ctx);
        if (message is null) { await Fail(ctx, 400, "bad_request", "The body is not a JSON object."); return; }
        if (NotifyRules.Problem(message) is { } bad) { await Fail(ctx, 400, bad.Code, bad.Text); return; }
        var app = ConnectedApps.Current(ctx)!;
        var ask = new NotifyAsk(app.Id, app.Name, app.Origin, message);
        var plan = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<ResolveNotice>(), ask, ctx.RequestAborted);
        if (!plan.Ok) { await Fail(ctx, 500, "failed", "The request could not be handled."); return; }
        if (plan.Value.Refusal is { } no) { await Fail(ctx, no.Status, no.Code, no.Message); return; }
        var outcome = await ctx.RequestServices.GetRequiredService<NoticeDelivery>().DeliverAsync(ask, plan.Value.Value!, ctx.RequestAborted);
        if (outcome.AppLimit) { await Fail(ctx, 429, "rate_limited", $"More than {NotifyRules.PerAppPerHour} messages an hour.", 600); return; }
        await Json(ctx, 200, w =>
        {
            w.WriteStartArray("results");
            foreach (var r in outcome.Results) { w.WriteStartObject(); if (r.Person is { } person) w.WriteString("person", person); w.WriteString("delivered", r.Delivered); w.WriteEndObject(); }
            w.WriteEndArray();
            if (outcome.Dropped is { } dropped) w.WriteString("dropped", dropped);
        });
    }
}
