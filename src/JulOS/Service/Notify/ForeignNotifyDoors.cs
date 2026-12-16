using System.Text.Json;
using Base.Accounts;
using Base.Data;
using Base.Service;
using Base.Web;
using JulOS.Tools;
using Microsoft.AspNetCore.Http.Features;
using Npgsql;

namespace JulOS.Notify;

/// <summary>
/// The check of the door of a foreign app (<see cref="NotifyPaths.Foreign"/>, decision 129): the bearer is the notify token the docker app was given with the client. Only its SHA-256 hash is stored (<c>foreign_clients.notify_hash</c>); the token counts only while the client's secret is the
/// one it was made with (<c>secret_version</c>), so a new secret, from the door or the centre's page, makes it worthless. Like <see cref="ConnectedApps"/> it reads the database itself (it is the check of a door, not a service) and it counts only the wrong tokens, per address and in a bucket of its
/// own, with at most 16 checks at the same moment; a locked address gets its failing requests refused without a count.
/// </summary>
public sealed class ForeignNotifyCheck(NpgsqlDataSource db, LoginLimiter limiter)
{
    private const string ItemKey = "julos.foreign-notify", Bucket = "foreign-notify";
    private const int MaxRunning = 16;

    public async ValueTask<bool> PassAsync(HttpContext ctx)
    {
        var key = ConnectedApps.LimitKey(ctx, Bucket);
        if (!limiter.TryBegin(key, MaxRunning)) return false;
        try
        {
            var found = ConnectedApps.BearerOf(ctx.Request) is { Length: >= 20 } token
                ? (await db.QueryAsync("select a.id, a.name, f.origin from foreign_clients f join oidc_apps a on a.id = f.oidc_app_id where f.notify_hash = $1 and f.secret_version = a.secret_changed_at",
                    r => new ForeignClient(r.GetGuid(0), r.GetString(1), r.GetString(2)), ctx.RequestAborted, JulOS.Hub.IssuerRules.Hash(token))).FirstOrDefault()
                : null;
            if (found is null)
            {
                if (limiter.Wait(key) <= TimeSpan.Zero) limiter.Fail(key);          // a locked address is not counted again
                return false;
            }
            ctx.Items[ItemKey] = found;
            return true;
        }
        finally { limiter.End(key); }
    }

    /// <summary>The client whose token passed in this request, or null.</summary>
    public static ForeignClient? Current(HttpContext ctx) => ctx.Items.TryGetValue(ItemKey, out var v) ? v as ForeignClient : null;
}

/// <summary>
/// <c>POST /api/apps/notify/v1/foreign</c> (decision 129): a foreign app tells its people something. The body is <c>{title, text, severity?, link?, key?, audience, to?}</c> (<see cref="ForeignNotifyRules"/>), at most 8 KB; the answer is 202 with what became of the message for each person,
/// as the door of the apps of the family answers. Who is reached is <see cref="ResolveForeignNotice"/>, the delivery, its limits (20 an hour for the client, 5 an hour for a person), the dedupe by key and the history are <see cref="NoticeDelivery"/>, the same as for an app of the family.
/// </summary>
internal static class ForeignNotifyDoors
{
    public static void MapForeignNotifyDoors(this IEndpointRouteBuilder app) => app.MapPost(NotifyPaths.Foreign, ctx => Handle(ctx)).ExcludeFromDescription();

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

    private static async Task Handle(HttpContext ctx)
    {
        var client = ForeignNotifyCheck.Current(ctx);
        if (client is null) { await Fail(ctx, 401, "unauthorized", "The token is not valid."); return; }          // the check of the door did not pass for this spelling of the path
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = NotifyPaths.BodyCap;
        JsonElement root;
        try
        {
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
            root = doc.RootElement.Clone();
        }
        catch (Exception e) when (e is JsonException or BadHttpRequestException) { await Fail(ctx, 400, "bad_request", "The body is not a JSON object."); return; }
        if (root.ValueKind != JsonValueKind.Object) { await Fail(ctx, 400, "bad_request", "The body is not a JSON object."); return; }
        string? Str(string name) => root.TryGetProperty(name, out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        // a field of the wrong type is a wrong field, never a default: a severity that is no text is not "info"
        bool Wrong(string name) => root.TryGetProperty(name, out var v) && v.ValueKind is not (JsonValueKind.String or JsonValueKind.Null);
        if (new[] { "title", "text", "severity", "link", "key", "audience", "to" }.Any(Wrong)) { await Fail(ctx, 400, "bad_request", "Every field is a text."); return; }

        var (message, problem) = ForeignNotifyRules.Check(client.Name, client.Origin, Str("title"), Str("text"), Str("severity"), Str("link"), Str("key"), Str("audience"), Str("to"));
        if (problem is { } bad) { await Fail(ctx, 400, bad.Code, bad.Text); return; }

        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        scope.SetClient(ctx.RequestServices.GetRequiredService<IClientReader>().Read(ctx));
        var plan = await scope.Run(ctx.RequestServices.GetRequiredService<ResolveForeignNotice>(), new ForeignAudienceAsk(client.Id, message!.Audience, message.To), ctx.RequestAborted);
        if (!plan.Ok) { await Fail(ctx, 500, "failed", "The request could not be handled."); return; }
        if (plan.Value.Refusal is { } no) { await Fail(ctx, no.Status, no.Code, no.Message); return; }
        var outcome = await ctx.RequestServices.GetRequiredService<NoticeDelivery>().DeliverAsync(new NotifyAsk(client.Id, client.Name, client.Origin, message.Message), plan.Value.Value!, ctx.RequestAborted, message.Level);
        if (outcome.AppLimit) { await Fail(ctx, 429, "rate_limited", $"More than {NotifyRules.PerAppPerHour} messages an hour.", 600); return; }
        await Json(ctx, 202, w =>
        {
            w.WriteStartArray("results");
            foreach (var r in outcome.Results) { w.WriteStartObject(); if (r.Person is { } person) w.WriteString("person", person); w.WriteString("delivered", r.Delivered); w.WriteEndObject(); }
            w.WriteEndArray();
            if (outcome.Dropped is { } dropped) w.WriteString("dropped", dropped);
        });
    }
}
