using System.Text;
using System.Text.Json;
using JulOS.Backend.Data;
using Npgsql;
using JulOS.Backend.Logic;
using JulOS.Backend.Modules;
using JulOS.Frontend.Auth;

namespace JulOS.Frontend.Modules;

/// <summary>
/// Module Caddy, DDNS und Dienste: standardmaessig aus (siehe docs/MODULES.md). Jeder Weg braucht eine Sitzung (ApiGuard);
/// ist der Schalter des Moduls aus, antwortet sein Weg 404. Die Wege nehmen keine Eingaben an: was geprueft wird, steht in den Einstellungen des Servers.
/// </summary>
internal static class ModuleEndpoints
{
    private static IResult Error(int status, string message) =>
        Results.Text(JsonSerializer.Serialize(new ErrorBody(message), AppJson.Default.ErrorBody), "application/json", Encoding.UTF8, status);

    private static IResult Off(string name) => Error(404, $"{name} ist auf diesem Server nicht eingeschaltet.");
    private static readonly TimeSpan Minute = TimeSpan.FromMinutes(1);

    private static bool Busy(HttpContext ctx, HitCounter hits, string what, int max) =>
        !hits.Allow($"modules-{what}:" + ((SessionIdentity)ctx.Items[ApiGuard.IdentityKey]!).UserId, max, Minute);

    private static IResult TooMany() => Error(429, "Zu viele Anfragen, bitte kurz warten.");

    public static IServiceCollection AddModules(this IServiceCollection services, IConfiguration config)
    {
        var settings = ModuleSettings.From(k => config[k]);
        services.AddSingleton(settings);
        services.AddSingleton(sp => new ModuleSwitches(settings.Env, sp.GetRequiredService<InstanceSettings>()));      // der Schalter am Server (Punkt 14)
        services.AddServices();
        services.AddSingleton(new CaddyModule(settings.Caddy));
        services.AddSingleton(sp =>
        {
            var d = settings.Ddns;
            IPublicIpSource? source = d.RouterUrl is not null ? new RouterIpSource(OutboundHttp.Create(), d.RouterUrl)
                : d.LookupUrl is not null ? new UrlIpSource(OutboundHttp.Create(), d.LookupUrl) : null;
            return new DdnsMonitor(d, source, new SystemResolver(), sp.GetRequiredService<TimeProvider>());
        });
        services.AddSingleton<IDdnsHistory>(sp => new DdnsHistoryStore(sp.GetRequiredService<NpgsqlDataSource>()));
        services.AddSingleton(sp =>
        {
            var d = settings.Ddns;
            IDnsProvider? provider = d.Provider switch
            {
                { Kind: "cloudflare" } p => new CloudflareProvider(OutboundHttp.Create(), p.CloudflareZone!, p.TokenFile),
                { Kind: "duckdns" } p => new DuckDnsProvider(OutboundHttp.Create(), p.TokenFile),
                { Kind: "generic" } p => new GenericUrlProvider(OutboundHttp.Create(), p.UpdateUrl!, p.AuthFile),
                _ => null,
            };
            return new DdnsUpdater(d, sp.GetRequiredService<DdnsMonitor>(), provider, sp.GetRequiredService<IDdnsHistory>(), sp.GetRequiredService<TimeProvider>());
        });
        services.AddHostedService<JulOS.Workers.DdnsAutoWorker>();
        return services;
    }

    public static void MapModules(this WebApplication app)
    {
        foreach (var w in app.Services.GetRequiredService<ModuleSettings>().Warnings) app.Logger.LogWarning("Module: {Message}", w);

        // Welche Module eingeschaltet sind (die Oberflaeche zeigt nur diese); verraet keine Einstellung ausser dem Schalter
        // Welche Module an sind (die Stufe nach Umgebung und Schalter) und, fuer die App "Apps", ob die Umgebung eines ausschaltet und ob diese Person den Schalter umlegen darf
        app.MapGet("/api/modules", async (HttpContext ctx, ModuleSwitches s, OidcAppStore apps) =>
        {
            var who = (SessionIdentity)ctx.Items[ApiGuard.IdentityKey]!;
            var canSwitch = await apps.OwnerIdAsync(ctx.RequestAborted) == who.UserId;
            return Results.Json(Modules(s, canSwitch), AppJson.Default.ModulesResponse);
        });

        // Der Schalter am Server (Punkt 14): nur der Eigentuemer, immer mit Freigabe durch den zweiten Faktor (StepUpPolicy.Always: auch wenn der Schalter dafuer aus ist; ein Code gilt fuer das eingestellte Zeitfenster), steht im Verlauf der Sicherheit.
        // Die Umgebung gewinnt: ein Modul, das sie ausschaltet, laesst sich hier nicht einschalten (409). Wirkt sofort, ohne Neustart.
        app.MapPut("/api/security/modules/{name}", async (string name, ModuleSwitchRequest body, HttpContext ctx, ModuleSwitches s, OidcAppStore apps, SecurityAuditStore audit, HitCounter hits) =>
        {
            var who = (SessionIdentity)ctx.Items[ApiGuard.IdentityKey]!;
            if (!ModuleSwitches.Names.Contains(name)) return Error(404, "Unbekanntes Modul.");
            if (await apps.OwnerIdAsync(ctx.RequestAborted) != who.UserId) return Error(403, "Nur der Eigentümer schaltet Module am Server.");
            if (!hits.Allow("security-write:" + who.UserId, 30, Minute)) return TooMany();
            if (body.On is not { } on) return Error(400, "Feld on fehlt.");
            if (on && s.Env(name).ForcedOff) return Error(409, $"Die Umgebung des Servers schaltet dieses Modul aus (JULOS_{name.ToUpperInvariant()}=off).");
            await s.SetAsync(name, on, ctx.RequestAborted);
            app.Logger.LogWarning("Module: {Module} am Server {State} von {User}", name, on ? "eingeschaltet" : "ausgeschaltet", who.UserName);
            await audit.AddAsync(who.UserName, on ? "module.on" : "module.off", name, CancellationToken.None);
            return Results.Json(Modules(s, canSwitch: true), AppJson.Default.ModulesResponse);
        });

        app.MapServices();

        app.MapGet("/api/modules/caddy/routes", async (HttpContext ctx, HitCounter hits, ModuleSwitches switches, CaddyModule caddy, CancellationToken ct) =>
        {
            if (!switches.On("caddy")) return Off("Caddy");
            if (Busy(ctx, hits, "caddy", 60)) return TooMany();
            return Results.Json(await caddy.ReadAsync(ct), AppJson.Default.CaddyListing);
        });

        app.MapGet("/api/modules/caddy/reachability", async (HttpContext ctx, HitCounter hits, ModuleSwitches switches, CaddyModule caddy, CancellationToken ct) =>
        {
            if (!switches.On("caddy")) return Off("Caddy");
            if (Busy(ctx, hits, "caddy-check", 12)) return TooMany();
            return Results.Json(await caddy.CheckAsync(ct), AppJson.Default.CaddyReachability);
        });

        // Zustand der Admin-API (und was Caddy ueber seine Ziele zaehlt), Zertifikate aus TLS-Handshakes, Konfiguration ohne Geheimnisse, Zugriffsprotokoll: alle ohne Eingaben
        app.MapGet("/api/modules/caddy/health", async (HttpContext ctx, HitCounter hits, ModuleSwitches switches, CaddyModule caddy, CancellationToken ct) =>
        {
            if (!switches.On("caddy")) return Off("Caddy");
            if (Busy(ctx, hits, "caddy-health", 30)) return TooMany();
            return Results.Json(await caddy.HealthAsync(ct), AppJson.Default.CaddyHealth);
        });

        app.MapGet("/api/modules/caddy/certificates", async (HttpContext ctx, HitCounter hits, ModuleSwitches switches, CaddyModule caddy, CancellationToken ct) =>
        {
            if (!switches.On("caddy")) return Off("Caddy");
            if (Busy(ctx, hits, "caddy-certs", 12)) return TooMany();
            return Results.Json(await caddy.CertificatesAsync(ct), AppJson.Default.CaddyCertificates);
        });

        app.MapGet("/api/modules/caddy/config", async (HttpContext ctx, HitCounter hits, ModuleSwitches switches, CaddyModule caddy, CancellationToken ct) =>
        {
            if (!switches.On("caddy")) return Off("Caddy");
            if (Busy(ctx, hits, "caddy-config", 12)) return TooMany();
            return Results.Json(await caddy.ConfigAsync(ct), AppJson.Default.CaddyConfigText);
        });

        app.MapGet("/api/modules/caddy/log", async (HttpContext ctx, HitCounter hits, ModuleSwitches switches, CaddyModule caddy, CancellationToken ct) =>
        {
            if (!switches.On("caddy")) return Off("Caddy");
            if (Busy(ctx, hits, "caddy-log", 30)) return TooMany();
            return Results.Json(await caddy.LogAsync(ct), AppJson.Default.CaddyLog);
        });

        app.MapGet("/api/modules/ddns/status", async (HttpContext ctx, HitCounter hits, ModuleSwitches switches, DdnsMonitor ddns, CancellationToken ct) =>
        {
            if (!switches.On("ddns")) return Off("DDNS");
            if (Busy(ctx, hits, "ddns", 30)) return TooMany();
            return Results.Json(await ddns.GetAsync(ct), AppJson.Default.DdnsStatus);
        });

        // Schreibstufe (JULOS_DDNS=control): Zustand der Einstellungen, Aktualisieren per Knopf, Verlauf. Nichts davon nimmt eine Adresse oder einen Namen vom Browser an.
        app.MapGet("/api/modules/ddns/control", (HttpContext ctx, HitCounter hits, ModuleSwitches switches, DdnsMonitor ddns, DdnsUpdater updater) =>
        {
            if (!switches.On("ddns")) return Off("DDNS");
            if (Busy(ctx, hits, "ddns-control", 30)) return TooMany();
            return Results.Json(updater.Info(), AppJson.Default.DdnsControlInfo);
        });

        app.MapGet("/api/modules/ddns/history", async (HttpContext ctx, HitCounter hits, ModuleSwitches switches, DdnsMonitor ddns, IDdnsHistory history, CancellationToken ct) =>
        {
            if (!switches.On("ddns")) return Off("DDNS");
            if (Busy(ctx, hits, "ddns-history", 30)) return TooMany();
            return Results.Json(new DdnsHistoryResponse([.. await history.RecentAsync(50, ct)]), AppJson.Default.DdnsHistoryResponse);
        });

        app.MapPost("/api/modules/ddns/update", async (HttpContext ctx, HitCounter hits, ModuleSwitches switches, DdnsMonitor ddns, DdnsUpdater updater, CancellationToken ct) =>
        {
            if (!switches.On("ddns")) return Off("DDNS");
            if (!updater.IsControl || switches.Mode("ddns") != ModuleMode.Control) return Error(403, "DDNS ist auf diesem Server nur zum Ansehen eingeschaltet (JULOS_DDNS=control erlaubt Aktualisieren).");
            if (!updater.CanUpdate) return Error(409, "Es ist kein DNS-Anbieter eingestellt (JULOS_DDNS_PROVIDER).");
            if (Busy(ctx, hits, "ddns-update", 3)) return TooMany();
            var result = await updater.UpdateAsync("button", ct);
            app.Logger.LogInformation("DDNS: Aktualisierung per Knopf, Ergebnis {Outcome}, Benutzer {User}", result.Outcome, ((SessionIdentity)ctx.Items[ApiGuard.IdentityKey]!).UserName);
            return Results.Json(result, AppJson.Default.DdnsUpdateResult);
        });
    }

    private static string Mode(ModuleMode m) => ModuleModes.Name(m);
    private static ModulesResponse Modules(ModuleSwitches s, bool canSwitch) =>
        new(Mode(s.Mode("caddy")), Mode(s.Mode("ddns")), Mode(s.Mode("services")), new ModuleSwitchesDto(canSwitch, [.. ModuleSwitches.Names.Where(n => s.Env(n).ForcedOff)]));
}

internal sealed record DdnsHistoryResponse(DdnsHistoryEntry[] Entries);
internal sealed record ModulesResponse(string Caddy, string Ddns, string Services, ModuleSwitchesDto Switches);
/// <summary>canSwitch: diese Person (der Eigentuemer) darf den Schalter am Server umlegen; forcedOff: Module, die die Umgebung ausschaltet (der Schalter hilft dort nicht)</summary>
internal sealed record ModuleSwitchesDto(bool CanSwitch, string[] ForcedOff);
internal sealed record ModuleSwitchRequest(bool? On);
