using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>
/// The image of an app of the store, served from JulOS's own origin (the browser never loads a foreign address): <c>/store/media/{app}/icon</c> and <c>/store/media/{app}/screenshots/{n}</c> (n 0 to 5). The owner of the centre alone, like the pages of the store; the session and the permission are checked before <c>Load</c>.
/// Every failure is a plain 404 (<see cref="StoreErrors.NotThere"/>). The answer is <see cref="StoreImageAnswer"/>: nosniff, a content policy that allows nothing, a private cache, an ETag.
/// </summary>
internal static class StoreMediaLoad
{
    public static async ValueTask Run(PageContext c, ReadStoreMedia read, int? shot)
    {
        var result = await c.Run(read, new MediaInput(c.Route("app") ?? "", shot));
        if (!result.Ok) { c.Fail(StoreErrors.NotThere); return; }
        c.File(new StoreImageAnswer(result.Value));
    }
}

/// <summary>The icon of an app (see <see cref="StoreMediaLoad"/>).</summary>
[Budget(Trips = 5)]
[Page("/store/media/{app}/icon", HubPermissions.Centre)]
public sealed class StoreIconPage(ReadStoreMedia read) : Page
{
    public override ValueTask Load(PageContext c) => StoreMediaLoad.Run(c, read, null);

    public override void Define(PageBody page) { }
}

/// <summary>A screenshot of an app (see <see cref="StoreMediaLoad"/>); a number that is not 0 to 5 is a 404 like any other failure.</summary>
[Budget(Trips = 5)]
[Page("/store/media/{app}/screenshots/{n}", HubPermissions.Centre)]
public sealed class StoreShotPage(ReadStoreMedia read) : Page
{
    public override ValueTask Load(PageContext c) =>
        StoreMediaLoad.Run(c, read, int.TryParse(c.Route("n"), System.Globalization.NumberStyles.None, System.Globalization.CultureInfo.InvariantCulture, out var n) && c.Route("n")!.Length == 1 && StoreRules.ShotOk(n) ? n : -1);

    public override void Define(PageBody page) { }
}

/// <summary>
/// The answer of the image route: the checked bytes with their type, <c>X-Content-Type-Options: nosniff</c>, the content policy <c>default-src 'none'; sandbox</c>, <c>Cache-Control: private, no-cache</c> (the browser keeps a copy and asks again with <c>If-None-Match</c>) and the ETag; a matching
/// <c>If-None-Match</c> is a 304 with no body.
/// </summary>
internal sealed class StoreImageAnswer(MediaView view) : IFileAnswer
{
    public async Task ExecuteAsync(HttpContext ctx)
    {
        var headers = ctx.Response.Headers;
        headers["X-Content-Type-Options"] = "nosniff";
        headers.ContentSecurityPolicy = "default-src 'none'; sandbox";
        headers.CacheControl = "private, no-cache";
        headers.ETag = view.ETag;
        if (Matches(ctx.Request.Headers.IfNoneMatch.ToString(), view.ETag)) { ctx.Response.StatusCode = StatusCodes.Status304NotModified; return; }
        ctx.Response.StatusCode = StatusCodes.Status200OK;
        ctx.Response.ContentType = view.ContentType;
        ctx.Response.ContentLength = view.Bytes.Length;
        if (HttpMethods.IsHead(ctx.Request.Method)) return;
        await ctx.Response.Body.WriteAsync(view.Bytes, ctx.RequestAborted);
    }

    /// <summary>Whether the request's <c>If-None-Match</c> names this ETag (a list, weak marks allowed, or <c>*</c>).</summary>
    internal static bool Matches(string header, string etag) =>
        header.Length > 0 && header.Split(',').Select(t => t.Trim()).Any(t => t == "*" || (t.StartsWith("W/", StringComparison.Ordinal) ? t[2..] : t) == etag);

    public ValueTask DisposeAsync() => ValueTask.CompletedTask;
}
