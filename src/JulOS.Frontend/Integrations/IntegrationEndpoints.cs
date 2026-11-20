using System.Text;
using System.Text.Json;
using JulOS.Backend.Data;
using JulOS.Backend.Integrations;
using JulOS.Backend.Logic;
using JulOS.Backend.Modules;
using JulOS.Frontend.Auth;

namespace JulOS.Frontend.Integrations;

internal sealed record IntegrationsResponse(IntegrationInfo[] Integrations);
internal sealed record IntegrationItemsResponse(IntegrationItem[] Items);
internal sealed record IntegrationStatsResponse(ItemStats[] Stats);
internal sealed record UpdatesResponse(UpdateInfo[] Updates);

/// <summary>
/// Die Integrationen (docs/INTEGRATIONS.md): eine Liste, je Integration Status, Konfiguration (ohne Geheimnisse), Test-Verbindung, Not-Aus, Verlauf. Jeder Weg braucht eine Sitzung (ApiGuard);
/// ist die Art am Server nicht eingeschaltet, antwortet er 404; Aenderungen brauchen zusaetzlich die Sonderkopfzeile und denselben Ursprung (ApiGuard). Der Browser nennt nie eine Adresse oder einen Pfad
/// des Ziels, nur die Id einer Integration und Ids aus deren letztem Abruf. Alle Regeln (Obergrenze, Pruefungen, Zwischenspeicher) stehen im <see cref="IntegrationHub"/>.
/// </summary>
internal static class IntegrationEndpoints
{
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private static IResult Error(int status, string message) =>
        Results.Text(JsonSerializer.Serialize(new ErrorBody(message), AppJson.Default.ErrorBody), "application/json", Encoding.UTF8, status);

    private static SessionIdentity Who(HttpContext ctx) => (SessionIdentity)ctx.Items[ApiGuard.IdentityKey]!;

    private static bool Busy(HttpContext ctx, HitCounter hits, string what, int max) => !hits.Allow($"integrations-{what}:" + Who(ctx).UserId, max, Minute);

    private static IResult TooMany() => Error(429, "Zu viele Anfragen, bitte kurz warten.");

    private static IResult Fail(Problem p) => p switch
    {
        Problem.Off => Error(404, "Die Integration ist auf diesem Server nicht eingeschaltet."),
        Problem.NotFound => Error(404, "Integration nicht gefunden."),
        Problem.Virtual => Error(409, "Dieser Eintrag kommt aus den Servereinstellungen und lässt sich hier nicht ändern."),
        Problem.AboveCeiling => Error(403, "Diese Stufe liegt über der Obergrenze des Servers."),
        Problem.BadName => Error(400, "Der Name muss 1 bis 60 Zeichen haben."),
        Problem.BadIcon => Error(400, "Unbekanntes Symbol."),
        Problem.BadLevel => Error(400, "Die Stufe muss off, read oder control sein."),
        Problem.BadAddress => Error(400, "Die Adresse ist ungültig (http:// oder https:// mit Host und Port, ohne Pfad, Benutzer und Passwort)."),
        Problem.AddressNotAllowed => Error(403, "Diese Adresse ist nicht erlaubt (Erlaubnisliste des Servers)."),
        Problem.NeedsHttps => Error(400, "Mit Zugangsdaten ist nur https erlaubt (http nur mit ausdrücklichem Haken und nur im eigenen Netz)."),
        Problem.AddressFromEnv => Error(409, "Die Adresse kommt aus den Servereinstellungen und lässt sich hier nicht ändern."),
        Problem.NoCredentials => Error(400, "Diese Integration braucht keine Zugangsdaten."),
        Problem.NoSecretKey => Error(409, "Passwörter speichern ist nicht eingerichtet (JULOS_SECRET_KEY fehlt)."),
        Problem.BadSecretFile => Error(400, "Der Pfad der Zugangsdaten-Datei ist ungültig (absoluter Pfad ohne .. )."),
        Problem.BadPin => Error(400, "Der Fingerabdruck muss aus 64 Hexadezimalzeichen bestehen (SHA-256)."),
        Problem.BadInterval => Error(400, "Das Intervall muss zwischen 10 und 3600 Sekunden liegen."),
        Problem.BadTimeout => Error(400, "Die Frist muss zwischen 2 und 30 Sekunden liegen."),
        Problem.BadBodyLimit => Error(400, "Die Größengrenze muss zwischen 64 und 2048 KB liegen."),
        Problem.NotHardened => Error(409, "Der Socket-Proxy lässt Schreibzugriffe durch, JulOS schaltet die Integration nicht ein. Am Proxy POST=0 setzen und alle nicht gebrauchten Abschnitte auf 0."),
        Problem.TestFailed => Error(409, "Das Ziel antwortet nicht wie erwartet. Die Test-Verbindung zeigt den Grund."),
        Problem.UnknownItem => Error(404, "Eintrag nicht gefunden."),
        Problem.LogsClosed => Error(403, "Das Protokoll dieses Eintrags ist nicht freigegeben (Label julos.logs=true)."),
        Problem.TooManyItems => Error(400, "Erlaubt sind 1 bis 12 Einträge je Abruf."),
        Problem.NotReadable => Error(409, "Die Integration ist ausgeschaltet oder pausiert."),
        _ => Error(400, "Ungültige Anfrage."),
    };

    public static IServiceCollection AddIntegrations(this IServiceCollection services, IConfiguration config)
    {
        var settings = new IntegrationSettings(k => config[k]);
        services.AddSingleton(settings);
        services.AddSingleton<IntegrationStore>();
        services.AddSingleton<IntegrationAuditStore>();
        services.AddSingleton<IIntegration, DockerIntegration>();
        services.AddSingleton<IVirtualIntegration>(sp => new CaddyVirtual(sp.GetRequiredService<CaddyModule>(), sp.GetRequiredService<ModuleSettings>()));
        services.AddSingleton<IVirtualIntegration>(sp => new DdnsVirtual(sp.GetRequiredService<DdnsMonitor>(), sp.GetRequiredService<ModuleSettings>()));
        services.AddSingleton(sp => new IntegrationHttpFactory(sp.GetRequiredService<IntegrationSettings>().Hosts()));
        services.AddSingleton<ISecretReader, IntegrationSecrets>();
        services.AddSingleton<IntegrationHub>();
        return services;
    }

    public static void MapIntegrations(this IEndpointRouteBuilder app)
    {
        var log = app.ServiceProvider.GetRequiredService<ILoggerFactory>().CreateLogger("Integrationen");
        foreach (var w in app.ServiceProvider.GetRequiredService<IntegrationHub>().Warnings()) log.LogWarning("Integrationen: {Message}", w);

        app.MapGet("/api/integrations", async (HttpContext ctx, HitCounter hits, IntegrationHub hub) =>
        {
            if (Busy(ctx, hits, "list", 60)) return TooMany();
            var list = await hub.ListAsync(ctx.RequestAborted);
            return list.Length == 0 ? Error(404, "Es ist keine Integration eingeschaltet.") : Results.Json(new IntegrationsResponse(list), AppJson.Default.IntegrationsResponse);
        });

        // Verlauf ueber alle sichtbaren Integrationen (die Aktivitaeten am Handy)
        app.MapGet("/api/integrations/audit", async (HttpContext ctx, HitCounter hits, IntegrationHub hub) =>
        {
            if (Busy(ctx, hits, "audit", 30)) return TooMany();
            var r = await hub.HistoryAsync(null, 10, ctx.RequestAborted);
            return Results.Json(new IntegrationAuditResponse(r.Value!), AppJson.Default.IntegrationAuditResponse);
        });

        // Update-Uebersicht ueber alle Integrationen, die Updates melden koennen
        app.MapGet("/api/integrations/updates", async (HttpContext ctx, HitCounter hits, IntegrationHub hub) =>
        {
            if (Busy(ctx, hits, "updates", 30)) return TooMany();
            return Results.Json(new UpdatesResponse(await hub.AllUpdatesAsync(ctx.RequestAborted)), AppJson.Default.UpdatesResponse);
        });

        app.MapGet("/api/integrations/{id}/config", async (string id, HttpContext ctx, HitCounter hits, IntegrationHub hub) =>
        {
            if (Busy(ctx, hits, "config", 60)) return TooMany();
            var r = await hub.GetInfoAsync(id, ctx.RequestAborted);
            return r.Ok ? Results.Json(r.Value, AppJson.Default.IntegrationInfo) : Fail(r.Problem);
        });

        app.MapPut("/api/integrations/{id}/config", async (string id, IntegrationConfigRequest body, HttpContext ctx, HitCounter hits, IntegrationHub hub) =>
        {
            if (Busy(ctx, hits, "write", 30)) return TooMany();
            var who = Who(ctx);
            var r = await hub.SetConfigAsync(id, body, new Actor(who.UserId, who.UserName), ctx.RequestAborted);
            if (r.Ok) log.LogInformation("Integration geändert: {Id}, Benutzer {User}", id, who.UserName);      // nie Werte, nie Geheimnisse
            return r.Ok ? Results.Json(r.Value, AppJson.Default.IntegrationInfo) : Fail(r.Problem);
        });

        app.MapGet("/api/integrations/{id}/status", async (string id, HttpContext ctx, HitCounter hits, IntegrationHub hub) =>
        {
            if (Busy(ctx, hits, "status", 120)) return TooMany();
            var r = await hub.StatusAsync(id, false, ctx.RequestAborted);
            return r.Ok ? Results.Json(r.Value, AppJson.Default.IntegrationStatus) : Fail(r.Problem);
        });

        app.MapPost("/api/integrations/{id}/check", async (string id, HttpContext ctx, HitCounter hits, IntegrationHub hub) =>
        {
            if (Busy(ctx, hits, "check", 6)) return TooMany();
            var r = await hub.StatusAsync(id, true, ctx.RequestAborted);
            return r.Ok ? Results.Json(r.Value, AppJson.Default.IntegrationStatus) : Fail(r.Problem);
        });

        app.MapGet("/api/integrations/{id}/items", async (string id, string? type, HttpContext ctx, HitCounter hits, IntegrationHub hub) =>
        {
            if (Busy(ctx, hits, "items", 120)) return TooMany();
            var r = await hub.ItemsAsync(id, type, ctx.RequestAborted);
            return r.Ok ? Results.Json(new IntegrationItemsResponse(r.Value!), AppJson.Default.IntegrationItemsResponse) : Fail(r.Problem);
        });

        // CPU und Speicher je Eintrag, nur fuer Ids aus dem letzten Abruf, hoechstens 12
        app.MapGet("/api/integrations/{id}/stats", async (string id, string? ids, HttpContext ctx, HitCounter hits, IntegrationHub hub) =>
        {
            if (Busy(ctx, hits, "stats", 30)) return TooMany();
            var list = (ids ?? "").Split(',', StringSplitOptions.RemoveEmptyEntries | StringSplitOptions.TrimEntries);
            var r = await hub.StatsAsync(id, list, ctx.RequestAborted);
            return r.Ok ? Results.Json(new IntegrationStatsResponse(r.Value!), AppJson.Default.IntegrationStatsResponse) : Fail(r.Problem);
        });

        app.MapGet("/api/integrations/{id}/logs", async (string id, string? item, int? tail, HttpContext ctx, HitCounter hits, IntegrationHub hub) =>
        {
            if (Busy(ctx, hits, "logs", 20)) return TooMany();
            var r = await hub.LogsAsync(id, item ?? "", tail ?? IntegrationHub.DefaultLogLines, ctx.RequestAborted);
            return r.Ok ? Results.Json(r.Value, AppJson.Default.LogTail) : Fail(r.Problem);
        });

        app.MapGet("/api/integrations/{id}/updates", async (string id, HttpContext ctx, HitCounter hits, IntegrationHub hub) =>
        {
            if (Busy(ctx, hits, "updates", 30)) return TooMany();
            var r = await hub.UpdatesAsync(id, false, ctx.RequestAborted);
            return r.Ok ? Results.Json(new UpdatesResponse(r.Value!), AppJson.Default.UpdatesResponse) : Fail(r.Problem);
        });

        app.MapPost("/api/integrations/{id}/test", async (string id, HttpContext ctx, HitCounter hits, IntegrationHub hub) =>
        {
            if (Busy(ctx, hits, "test", 6)) return TooMany();
            var who = Who(ctx);
            var r = await hub.TestAsync(id, new Actor(who.UserId, who.UserName), ctx.RequestAborted);
            return r.Ok ? Results.Json(r.Value, AppJson.Default.IntegrationTest) : Fail(r.Problem);
        });

        // Not-Aus: wirkt sofort, loescht nichts
        app.MapPost("/api/integrations/{id}/pause", (string id, HttpContext ctx, HitCounter hits, IntegrationHub hub) => Pause(id, true, ctx, hits, hub));
        app.MapPost("/api/integrations/{id}/resume", (string id, HttpContext ctx, HitCounter hits, IntegrationHub hub) => Pause(id, false, ctx, hits, hub));

        app.MapGet("/api/integrations/{id}/audit", async (string id, HttpContext ctx, HitCounter hits, IntegrationHub hub) =>
        {
            if (Busy(ctx, hits, "audit", 30)) return TooMany();
            var r = await hub.HistoryAsync(id, 50, ctx.RequestAborted);
            return r.Ok ? Results.Json(new IntegrationAuditResponse(r.Value!), AppJson.Default.IntegrationAuditResponse) : Fail(r.Problem);
        });

        static async Task<IResult> Pause(string id, bool paused, HttpContext ctx, HitCounter hits, IntegrationHub hub)
        {
            if (Busy(ctx, hits, "pause", 12)) return TooMany();
            var who = Who(ctx);
            var r = await hub.PauseAsync(id, paused, new Actor(who.UserId, who.UserName), ctx.RequestAborted);
            return r.Ok ? Results.Json(r.Value, AppJson.Default.IntegrationInfo) : Fail(r.Problem);
        }
    }
}
