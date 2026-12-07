using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Service;
using JulOS.Links;
using JulOS.Tools;
using Microsoft.AspNetCore.Http.Features;

namespace JulOS.Vault;

/// <summary>
/// The vault door (docs/VAULT.md, decisions 41 to 45): an own door (SEC-07) under <see cref="VaultPaths.Prefix"/>; the bearer is the connect key of any app with the right <c>vault</c> and that app is the namespace. The doors only read the request and write the answer;
/// the rules are the services. Wrong keys are counted and limited by the base (<c>ConnectedApps.PassAsync</c>). The JSON is written by hand, a stored value is written as it was stored (never read into a model, so JulOS stays blind to it).
/// </summary>
internal static class VaultDoors
{
    public static ValueTask<bool> Check(HttpContext ctx) => ctx.RequestServices.GetRequiredService<ConnectedApps>().PassAsync(ctx, LinkRules.Vault);

    public static void MapVaultDoors(this IEndpointRouteBuilder app)
    {
        app.MapGet(VaultPaths.Entries, ctx => List(ctx)).ExcludeFromDescription();
        app.MapGet(VaultPaths.Entry, ctx => Read(ctx)).ExcludeFromDescription();
        app.MapPut(VaultPaths.Entry, ctx => Put(ctx)).ExcludeFromDescription();
        app.MapDelete(VaultPaths.Entry, ctx => Delete(ctx)).ExcludeFromDescription();
    }

    private static VaultAsk Ask(HttpContext ctx, byte[]? body = null) =>
        new(ConnectedApps.Current(ctx)!.Id, ctx.Request.Headers[VaultPaths.PersonHeader].ToString() is { Length: > 0 } p ? p : null, ctx.Request.RouteValues["key"] as string, ctx.Request.Headers.IfMatch.Count > 0 ? ctx.Request.Headers.IfMatch.ToString() : null, body);

    private static RequestScope Scope(HttpContext ctx)
    {
        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        scope.SetClient(ctx.RequestServices.GetRequiredService<IClientReader>().Read(ctx));
        return scope;
    }

    private static async Task Json(HttpContext ctx, int status, Action<Utf8JsonWriter> write)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms)) { w.WriteStartObject(); write(w); w.WriteEndObject(); }
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-store";
        await ctx.Response.Body.WriteAsync(ms.ToArray(), ctx.RequestAborted);
    }

    private static Task Fail(HttpContext ctx, DoorRefusal f, int? version = null) => Json(ctx, f.Status, w =>
    {
        w.WriteStartObject("error"); w.WriteString("code", f.Code); w.WriteString("message", f.Message); w.WriteEndObject();
        if (version is { } v) w.WriteNumber("version", v);
    });

    private static Task Fail(HttpContext ctx, Base.Core.Error e) => Fail(ctx, new DoorRefusal(500, "failed", "The request could not be handled."));

    private static async Task List(HttpContext ctx)
    {
        var result = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<ReadVaultEntries>(), Ask(ctx), ctx.RequestAborted);
        if (!result.Ok) { await Fail(ctx, result.Error!); return; }
        if (result.Value.Refusal is { } no) { await Fail(ctx, no); return; }
        await Json(ctx, 200, w =>
        {
            w.WriteStartArray("entries");
            foreach (var e in result.Value.Value!.Entries) { w.WriteStartObject(); w.WriteString("key", e.Key); w.WriteNumber("version", e.Version); w.WriteNumber("size", e.Size); w.WriteString("updated", e.Updated.ToString("O")); w.WriteEndObject(); }
            w.WriteEndArray();
        });
    }

    private static async Task Read(HttpContext ctx)
    {
        var result = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<ReadVaultEntry>(), Ask(ctx), ctx.RequestAborted);
        if (!result.Ok) { await Fail(ctx, result.Error!); return; }
        if (result.Value.Refusal is { } no) { await Fail(ctx, no); return; }
        var e = result.Value.Value!;
        await Json(ctx, 200, w => { w.WriteString("key", e.Key); w.WriteNumber("version", e.Version); w.WriteString("updated", e.Updated.ToString("O")); w.WritePropertyName("value"); w.WriteRawValue(e.Value, skipInputValidation: true); });
    }

    /// <summary>The body as bytes, at most the cap; null when it is over (413). A declared length over the cap is refused before anything is read.</summary>
    private static async Task<byte[]?> BodyAsync(HttpContext ctx)
    {
        if (ctx.Request.ContentLength is { } len && len > VaultRules.BodyCap) return null;
        if (ctx.Features.Get<IHttpMaxRequestBodySizeFeature>() is { IsReadOnly: false } limit) limit.MaxRequestBodySize = VaultRules.BodyCap;
        try
        {
            using var ms = new MemoryStream();
            await ctx.Request.Body.CopyToAsync(ms, ctx.RequestAborted);
            return ms.Length > VaultRules.BodyCap ? null : ms.ToArray();
        }
        catch (BadHttpRequestException) { return null; }
    }

    private static async Task Put(HttpContext ctx)
    {
        var body = await BodyAsync(ctx);
        if (body is null) { await Fail(ctx, VaultRefusals.TooLarge); return; }
        var result = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<PutVaultEntry>(), Ask(ctx, body), ctx.RequestAborted);
        if (!result.Ok) { await Fail(ctx, result.Error!); return; }
        if (result.Value.Refusal is { } no) { await Fail(ctx, no); return; }
        var done = result.Value.Value!;
        if (done.Conflict) { await Fail(ctx, VaultRefusals.Conflict, done.Version); return; }
        await Json(ctx, 200, w => { w.WriteString("key", done.Key); w.WriteNumber("version", done.Version); });
    }

    private static async Task Delete(HttpContext ctx)
    {
        var result = await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<DeleteVaultEntry>(), Ask(ctx), ctx.RequestAborted);
        if (!result.Ok) { await Fail(ctx, result.Error!); return; }
        if (result.Value.Refusal is { } no) { await Fail(ctx, no); return; }
        if (result.Value.Value!.Conflict) { await Fail(ctx, VaultRefusals.Conflict, result.Value.Value.Version); return; }
        ctx.Response.StatusCode = 204;
    }
}
