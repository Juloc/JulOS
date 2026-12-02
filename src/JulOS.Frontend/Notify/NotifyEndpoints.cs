using System.Text;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Frontend.Auth;

namespace JulOS.Frontend.Notify;

/// <summary>Meldungen von Apps (docs/SCOPE-HUB.md Teil d): das Tor der Apps (Schluessel) und die Einstellungen der Person je App (Sitzung).</summary>
internal static class NotifyEndpoints
{
    public static IServiceCollection AddNotify(this IServiceCollection services)
    {
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Add(NotifyJson.Default));
        services.AddSingleton<AppNotifyStore>();
        services.AddSingleton<JulOS.Backend.Logic.NotifyDedupe>();
        services.AddSingleton<NotifyGateway>();
        return services;
    }

    private static IResult Error(int status, string message) =>
        Results.Text(JsonSerializer.Serialize(new ErrorBody(message), AppJson.Default.ErrorBody), "application/json", Encoding.UTF8, status);

    public static void MapNotify(this IEndpointRouteBuilder app)
    {
        app.MapPost(NotifyGateway.Path, (HttpContext ctx, NotifyGateway gw) => gw.HandleAsync(ctx));

        // Die Einstellungen der angemeldeten Person: die Apps mit notify und ihre Wahl
        app.MapGet("/api/apps/notify", async (HttpContext ctx, AppNotifyStore store) =>
        {
            var me = ((SessionIdentity)ctx.Items[ApiGuard.IdentityKey]!).UserId;
            var list = await store.AppsAsync(me, ctx.RequestAborted);
            return Results.Json(new NotifyAppsDto([.. list.Select(a => new NotifyAppDto(a.AiAppId, a.Name, a.Origin, a.Choice))]), NotifyJson.Default.NotifyAppsDto);
        });

        app.MapPut("/api/apps/notify/{id:guid}", async (Guid id, NotifyChoiceRequest body, HttpContext ctx, AppNotifyStore store) =>
        {
            if (body.Choice is not ("hub" or "app")) return Error(400, "choice: hub oder app.");
            var me = ((SessionIdentity)ctx.Items[ApiGuard.IdentityKey]!).UserId;
            return await store.SetChoiceAsync(me, id, body.Choice, ctx.RequestAborted) ? Results.NoContent() : Error(404, "App nicht gefunden.");
        });
    }
}
