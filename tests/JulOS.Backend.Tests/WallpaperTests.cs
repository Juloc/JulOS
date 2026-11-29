using System.Net;
using System.Net.Http.Headers;
using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using static JulOS.Backend.Tests.ApiKit;

namespace JulOS.Backend.Tests;

/// <summary>Eigenes Hintergrundbild (docs/SHELL-UMBAU.md, Punkt 19): Erkennung an der Signatur, Größe, fremde Bilder, Kopfzeilen. Keine Optik.</summary>
public sealed class WallpaperTests
{
    private static byte[] Png(int extra = 100) => [0x89, 0x50, 0x4E, 0x47, 0x0D, 0x0A, 0x1A, 0x0A, .. new byte[extra]];
    private static byte[] Jpeg(int extra = 100) => [0xFF, 0xD8, 0xFF, 0xE0, .. new byte[extra]];
    private static byte[] Webp(int extra = 100) => [.. "RIFF"u8.ToArray(), 0, 0, 0, 0, .. "WEBP"u8.ToArray(), .. new byte[extra]];

    private static HttpRequestMessage Put(string cookie, byte[] body, string type = "image/png")
    {
        var req = Req(HttpMethod.Put, "/api/wallpaper", cookie);
        req.Content = new ByteArrayContent(body);
        req.Content.Headers.ContentType = new MediaTypeHeaderValue(type);
        return req;
    }

    private static async Task<(string Cookie, Guid Id)> SecondUserAsync(TestDb db)
    {
        var id = await db.ScalarAsync<Guid>("insert into users (name, password_hash, totp_secret, totp_confirmed) values ('fremd', 'x', 'x', true) returning id");
        var token = await new SessionStore(db.Data).CreateAsync(id, "127.0.0.1", "test");
        return ("julos_sid=" + token, id);
    }

    [Fact]
    public void Only_png_jpeg_and_webp_are_accepted_by_their_first_bytes_and_within_the_size_limit()
    {
        Assert.Equal("image/png", WallpaperRules.Detect(Png()));
        Assert.Equal("image/jpeg", WallpaperRules.Detect(Jpeg()));
        Assert.Equal("image/webp", WallpaperRules.Detect(Webp()));
        Assert.Null(WallpaperRules.Detect("<svg xmlns='http://www.w3.org/2000/svg'><script>alert(1)</script></svg>"u8.ToArray().Concat(new byte[100]).ToArray()));
        Assert.Null(WallpaperRules.Detect("GIF89a"u8.ToArray().Concat(new byte[100]).ToArray()));
        Assert.Null(WallpaperRules.Detect("<html><body>x</body></html>"u8.ToArray().Concat(new byte[100]).ToArray()));
        Assert.Null(WallpaperRules.Detect(Png(10)));                                     // zu klein
        Assert.Null(WallpaperRules.Detect(new byte[WallpaperRules.MinBytes]));                 // Nullen
        Assert.Equal("image/png", WallpaperRules.Detect(Png(WallpaperRules.MaxBytes - 8)));    // genau die Grenze
        Assert.Null(WallpaperRules.Detect(Png(WallpaperRules.MaxBytes - 7)));                  // ein Byte darüber
        Assert.Null(WallpaperRules.Detect("RIFF\0\0\0\0WAVE"u8.ToArray().Concat(new byte[100]).ToArray()));   // RIFF, aber kein WebP
    }

    [Fact]
    public async Task Every_wallpaper_route_needs_a_session_and_writes_need_the_special_header()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db);
        var c = app.Http();
        var (cookie, _) = await SignedInAsync(c, db);
        foreach (var m in new[] { HttpMethod.Get, HttpMethod.Put, HttpMethod.Delete })
            Assert.Equal(HttpStatusCode.Unauthorized, (await c.SendAsync(Req(m, "/api/wallpaper", null))).StatusCode);
        var noHeader = new HttpRequestMessage(HttpMethod.Put, "/api/wallpaper") { Content = new ByteArrayContent(Png()) };
        noHeader.Headers.Add("Cookie", cookie);
        Assert.NotEqual(HttpStatusCode.OK, (await c.SendAsync(noHeader)).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.SendAsync(Req(HttpMethod.Get, "/api/wallpaper", cookie))).StatusCode);
    }

    [Fact]
    public async Task A_picture_is_stored_per_user_served_with_safe_headers_and_never_to_someone_else()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db);
        var c = app.Http();
        var (cookie, _) = await SignedInAsync(c, db);
        var (theirs, _) = await SecondUserAsync(db);
        var png = Png(5000);
        var put = await c.SendAsync(Put(cookie, png, "text/html"));                            // der behauptete Typ zählt nicht
        Assert.Equal(HttpStatusCode.OK, put.StatusCode);
        Assert.Equal(1, (await Json(put)).GetProperty("version").GetInt32());

        var got = await c.SendAsync(Req(HttpMethod.Get, "/api/wallpaper", cookie));
        Assert.Equal(HttpStatusCode.OK, got.StatusCode);
        Assert.Equal("image/png", got.Content.Headers.ContentType!.MediaType);
        Assert.Equal(png, await got.Content.ReadAsByteArrayAsync());
        Assert.Equal("nosniff", got.Headers.GetValues("X-Content-Type-Options").Single());
        Assert.Equal("sandbox", got.Headers.GetValues("Content-Security-Policy").Single());
        var cc = string.Join(",", got.Headers.GetValues("Cache-Control").Concat(got.Content.Headers.Where(h => h.Key == "Cache-Control").SelectMany(h => h.Value))); Assert.Contains("private", cc); Assert.DoesNotContain("no-store", cc);
        var etag = got.Headers.GetValues("ETag").Single();

        var again = Req(HttpMethod.Get, "/api/wallpaper", cookie); again.Headers.Add("If-None-Match", etag);
        Assert.Equal(HttpStatusCode.NotModified, (await c.SendAsync(again)).StatusCode);

        // ein anderer Benutzer sieht es nicht und kann es nicht entfernen
        Assert.Equal(HttpStatusCode.NotFound, (await c.SendAsync(Req(HttpMethod.Get, "/api/wallpaper", theirs))).StatusCode);
        Assert.Equal(HttpStatusCode.NoContent, (await c.SendAsync(Req(HttpMethod.Delete, "/api/wallpaper", theirs))).StatusCode);
        Assert.Equal(HttpStatusCode.OK, (await c.SendAsync(Req(HttpMethod.Get, "/api/wallpaper", cookie))).StatusCode);

        // ein neues Bild zählt die Fassung hoch und ändert den ETag
        var second = await c.SendAsync(Put(cookie, Jpeg(300)));
        Assert.Equal(2, (await Json(second)).GetProperty("version").GetInt32());
        var next = await c.SendAsync(Req(HttpMethod.Get, "/api/wallpaper", cookie));
        Assert.Equal("image/jpeg", next.Content.Headers.ContentType!.MediaType);
        Assert.NotEqual(etag, next.Headers.GetValues("ETag").Single());

        Assert.Equal(HttpStatusCode.NoContent, (await c.SendAsync(Req(HttpMethod.Delete, "/api/wallpaper", cookie))).StatusCode);
        Assert.Equal(HttpStatusCode.NotFound, (await c.SendAsync(Req(HttpMethod.Get, "/api/wallpaper", cookie))).StatusCode);
    }

    [Fact]
    public async Task Wrong_files_and_too_big_pictures_are_refused_and_nothing_is_stored()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db);
        var c = app.Http();
        var (cookie, _) = await SignedInAsync(c, db);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.SendAsync(Put(cookie, "<svg onload=alert(1)>"u8.ToArray().Concat(new byte[200]).ToArray()))).StatusCode);
        Assert.Equal(HttpStatusCode.BadRequest, (await c.SendAsync(Put(cookie, new byte[10]))).StatusCode);
        Assert.Equal(HttpStatusCode.RequestEntityTooLarge, (await c.SendAsync(Put(cookie, Png(WallpaperRules.MaxBytes)))).StatusCode);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from user_wallpaper"));
    }

    [Fact]
    public async Task The_picture_goes_with_the_account_and_writes_are_rate_limited()
    {
        await using var db = await TestDb.CreateAsync();
        await using var app = new Server(db);
        var c = app.Http();
        var (cookie, id) = await SignedInAsync(c, db);
        await new WallpaperStore(db.Data).SetAsync(id, "image/png", Png(), TestContext.Current.CancellationToken);
        var codes = new List<HttpStatusCode>();
        for (var i = 0; i < JulOS.Frontend.Settings.WallpaperEndpoints.WritesPerMinute + 3; i++) codes.Add((await c.SendAsync(Put(cookie, Png(200 + i)))).StatusCode);
        Assert.Equal(HttpStatusCode.TooManyRequests, codes[^1]);
        await db.ExecAsync("delete from users where id = $1", id);
        Assert.Equal(0, await db.ScalarAsync<long>("select count(*) from user_wallpaper"));
    }
}
