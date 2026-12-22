using Base.Accounts;
using Base.Service;
using Base.Ui;
using Base.Web;

namespace JulOS.Google;

/// <summary>
/// <c>GET /outside/google/callback</c> (decision 145): the ONE address entered at Google. Public, no session, and it sets and reads no cookie (the request's cookies are dropped before anything looks at them, the error page's too).
/// With exactly one state and one code or error it takes the registered start and answers <c>303</c> to the registered origin of that app with only <c>state</c> and <c>code</c>, or <c>state</c> and <c>error=denied</c>. The target comes from
/// the row, never from the request (not its query, not Host, Referer or a forwarded header). Everything else is the plain error page and no redirect. <c>no-store</c> and <c>no-referrer</c> on every answer, a limit per address,
/// and no line of a log or of the history holds the query, the code or the state: nothing here writes one.
/// </summary>
internal static class GoogleCallbackDoor
{
    public static void MapGoogleCallback(this IEndpointRouteBuilder app) => app.MapGet(GooglePaths.CallbackPath, Handle).ExcludeFromDescription();

    private static async Task Handle(HttpContext ctx)
    {
        ctx.Request.Headers.Remove("Cookie");
        ctx.Response.Headers.CacheControl = "no-store";
        ctx.Response.Headers["Referrer-Policy"] = "no-referrer";
        var client = ctx.RequestServices.GetRequiredService<IClientReader>().Read(ctx);
        if (!ctx.RequestServices.GetRequiredService<RateLimit>().Allow("google-callback", client.Address, GooglePaths.CallbacksPerMinute, out var wait))
        {
            await Page(ctx, StatusCodes.Status429TooManyRequests, wait);
            return;
        }
        var q = ctx.Request.Query;
        if (GoogleRules.Answer(q["state"], q["code"], q["error"]) is not { } answer)
        {
            await Page(ctx, StatusCodes.Status400BadRequest, 0);
            return;
        }
        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        scope.SetClient(client);
        var taken = await scope.Run(ctx.RequestServices.GetRequiredService<TakeGoogleReturn>(), new GoogleTakeAsk(ConnectRules.Hash(answer.State)), ctx.RequestAborted);
        if (!taken.Ok || taken.Value.Origin is not { } origin || GoogleRules.Target(origin, answer.State, answer.Code) is not { } target)
        {
            await Page(ctx, StatusCodes.Status400BadRequest, 0);
            return;
        }
        ctx.Response.StatusCode = StatusCodes.Status303SeeOther;
        ctx.Response.Headers.Location = target;
    }

    private static Task Page(HttpContext ctx, int status, int retryAfter) =>
        ctx.RequestServices.GetRequiredService<ErrorPages>().WriteAsync(ctx, status, retryAfter, status == 429 ? "Too many requests." : "This sign-in cannot be finished.");
}
