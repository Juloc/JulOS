using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Service;
using JulOS.Tools;
using Microsoft.AspNetCore.Http.Features;

namespace JulOS.Links;

/// <summary>
/// The door of the AI app's handover (<see cref="AiPaths"/>, decision 113): <c>POST /api/ai/v1/handover</c>, an own door under <see cref="Base.Web.ApiDoor"/> (SEC-07, no cookie, no Origin). The check: the bearer is the connect key of an app that holds the right
/// <see cref="LinkRules.AiHost"/> (<c>ConnectedApps.PassAsync</c>: wrong keys are counted and limited by the base) and whose address is the setting <c>tools.ai_origin</c>; anything else is 401 <c>unauthorized</c>. The door reads the body (at most 2 KB) and
/// writes the answer; the rules are <see cref="HandOverAiKey"/>. Errors have the form <c>{"error":{"code","message"}}</c>. The key is read into the ask and nowhere else: not into a log, not into a message.
/// </summary>
internal static class AiDoors
{
    public static async ValueTask<bool> Check(HttpContext ctx)
    {
        var sp = ctx.RequestServices;
        if (!await sp.GetRequiredService<ConnectedApps>().PassAsync(ctx, LinkRules.AiHost)) return false;
        var app = ConnectedApps.Current(ctx)!;
        return await sp.GetRequiredService<ToolSettings>().AiOriginAsync(ctx.RequestAborted) is { } origin && string.Equals(ConnectRules.OriginOf(app.Origin), origin, StringComparison.OrdinalIgnoreCase);
    }

    /// <summary>The refusals of the guard itself (a key that does not pass, a body over the cap) in the form of this door.</summary>
    public static Task Refuse(HttpContext ctx, Error e) => Fail(ctx, e.Status switch
    {
        401 => new DoorRefusal(401, "unauthorized", "The key is not valid."),
        413 => new DoorRefusal(413, "request_too_large", "The request is too large."),
        var status => new DoorRefusal(status, e.Code, e.Message),
    });

    public static void MapAiDoors(this IEndpointRouteBuilder app) => app.MapPost(AiPaths.Handover, ctx => Handover(ctx)).ExcludeFromDescription();

    private static async Task Fail(HttpContext ctx, DoorRefusal f)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteStartObject("error"); w.WriteString("code", f.Code); w.WriteString("message", f.Message); w.WriteEndObject();
            w.WriteEndObject();
        }
        ctx.Response.StatusCode = f.Status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-store";
        await ctx.Response.WriteAsync(Encoding.UTF8.GetString(ms.ToArray()), Encoding.UTF8);
    }

    /// <summary>The key of the body: the text of <c>key</c>, null when the body is an object without that text (the service says 400); a refusal when the body is no JSON object or too large.</summary>
    private static async Task<(string? Key, DoorRefusal? Refusal)> ReadAsync(HttpContext ctx)
    {
        var bad = new DoorRefusal(400, "bad_request", "The body is missing or not valid JSON.");
        var large = new DoorRefusal(413, "request_too_large", "The request is too large.");
        if (ctx.Request.ContentLength is { } len && len > AiPaths.BodyCap) return (null, large);
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = AiPaths.BodyCap;
        try
        {
            using var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms, ctx.RequestAborted);
            if (ms.Length > AiPaths.BodyCap) return (null, large);
            if (ms.Length == 0) return (null, bad);
            using var doc = JsonDocument.Parse(ms.ToArray());
            if (doc.RootElement.ValueKind != JsonValueKind.Object) return (null, bad);
            return (doc.RootElement.TryGetProperty("key", out var k) && k.ValueKind == JsonValueKind.String ? k.GetString() : null, null);
        }
        catch (JsonException) { return (null, bad); }
        catch (BadHttpRequestException) { return (null, large); }
    }

    private static async Task Handover(HttpContext ctx)
    {
        var (key, refused) = await ReadAsync(ctx);
        if (refused is not null) { await Fail(ctx, refused); return; }
        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        scope.SetClient(ctx.RequestServices.GetRequiredService<IClientReader>().Read(ctx));
        var result = await scope.Run(ctx.RequestServices.GetRequiredService<HandOverAiKey>(), new HandoverAsk(ConnectedApps.Current(ctx)!.Id, key), ctx.RequestAborted);
        if (!result.Ok) { await Fail(ctx, new DoorRefusal(500, "failed", "The request could not be handled.")); return; }
        if (result.Value.Refusal is { } no) { await Fail(ctx, no); return; }
        ctx.Response.StatusCode = 204;
    }
}
