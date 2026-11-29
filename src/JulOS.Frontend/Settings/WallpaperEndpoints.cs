using System.Text;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Frontend.Auth;

namespace JulOS.Frontend.Settings;

internal sealed record WallpaperSaved(int Version);

/// <summary>
/// Eigenes Hintergrundbild (docs/SHELL-UMBAU.md, Punkt 19): GET liefert nur das eigene Bild, PUT ersetzt es (die Bytes im Rumpf, höchstens 4 MB, PNG, JPEG oder WebP nach der Signatur),
/// DELETE entfernt es. Alles hinter der Sitzung; Änderungen brauchen wie überall den Kopf und denselben Ursprung. Das Bild kommt mit dem erkannten Typ, nosniff und
/// „Content-Security-Policy: sandbox“ zurück, es kann also nichts ausführen.
/// </summary>
internal static class WallpaperEndpoints
{
    public const int WritesPerMinute = 20;

    private static IResult Fail(int status, string message) =>
        Results.Text(JsonSerializer.Serialize(new ErrorBody(message), AppJson.Default.ErrorBody), "application/json", Encoding.UTF8, status);

    public static void MapWallpaper(this IEndpointRouteBuilder app)
    {
        app.MapGet("/api/wallpaper", async (HttpContext ctx, WallpaperStore store) =>
        {
            var id = (SessionIdentity)ctx.Items[ApiGuard.IdentityKey]!;
            var row = await store.GetAsync(id.UserId, ctx.RequestAborted);
            if (row is null) return Fail(404, "Kein eigenes Bild.");
            var etag = $"\"w{row.Version}\"";
            ctx.Response.Headers["ETag"] = etag;
            ctx.Response.Headers["Cache-Control"] = "private, no-cache";           // immer nachfragen (ETag): ein neues Bild gilt sofort
            ctx.Response.Headers["Content-Security-Policy"] = "sandbox";
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            if (ctx.Request.Headers.IfNoneMatch.ToString() == etag) return Results.StatusCode(StatusCodes.Status304NotModified);
            return Results.Bytes(row.Data, row.ContentType);
        });

        app.MapPut("/api/wallpaper", async (HttpContext ctx, WallpaperStore store, HitCounter hits) =>
        {
            var id = (SessionIdentity)ctx.Items[ApiGuard.IdentityKey]!;
            if (!hits.Allow("wallpaper:" + id.UserId, WritesPerMinute, TimeSpan.FromMinutes(1))) return Fail(429, "Zu viele Anfragen, bitte kurz warten.");
            if (ctx.Request.ContentLength is > WallpaperRules.MaxBytes) return Fail(413, "Das Bild ist größer als 4 MB.");
            // höchstens eine Byte mehr als erlaubt lesen: ein Rumpf ohne Längenangabe wird so nicht ganz in den Speicher gezogen
            using var ms = new MemoryStream();
            var buffer = new byte[64 * 1024];
            int n;
            while ((n = await ctx.Request.Body.ReadAsync(buffer, ctx.RequestAborted)) > 0)
            {
                ms.Write(buffer, 0, n);
                if (ms.Length > WallpaperRules.MaxBytes) return Fail(413, "Das Bild ist größer als 4 MB.");
            }
            var data = ms.ToArray();
            var type = WallpaperRules.Detect(data);
            if (type is null) return Fail(400, "Das ist kein PNG, JPEG oder WebP-Bild (oder es ist zu klein).");
            var version = await store.SetAsync(id.UserId, type, data, ctx.RequestAborted);
            return Results.Json(new WallpaperSaved(version), AppJson.Default.WallpaperSaved);
        });

        app.MapDelete("/api/wallpaper", async (HttpContext ctx, WallpaperStore store) =>
        {
            var id = (SessionIdentity)ctx.Items[ApiGuard.IdentityKey]!;
            await store.DeleteAsync(id.UserId, ctx.RequestAborted);
            return Results.NoContent();
        });
    }
}
