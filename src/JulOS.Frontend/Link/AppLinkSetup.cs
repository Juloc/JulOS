using JulOS.Backend.Data;
using JulOS.Backend.Logic;

namespace JulOS.Frontend.Link;

internal static class AppLinkSetup
{
    /// <summary>Verbinden einer App durch einmaliges Anmelden (docs/SCOPE-HUB.md Teil e): Speicher, Dienst und die Sperre fuer falsche Vorlagen.</summary>
    public static IServiceCollection AddAppLink(this IServiceCollection services)
    {
        // JSON ohne Reflection: die Typen stehen in LinkJson (die Tests laufen mit Reflection und merken ein Fehlen nicht: AppLinkTests)
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Add(LinkJson.Default));
        // Die Schluessel der verbundenen Apps (Tabelle ai_apps) und das Tor fuer Schluessel ohne Cookie mit seiner Sperre bei falschen Schluesseln
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Add(AppKeyJson.Default));
        services.AddSingleton<AiAppStore>();
        services.AddSingleton(sp => new AiAuthLimiter(sp.GetRequiredService<TimeProvider>()));
        services.AddSingleton<AppKeyGate>();
        services.AddSingleton<AppLinkStore>();
        services.AddSingleton<AppLinkService>();
        services.AddSingleton<AppInstallStore>();
        services.AddSingleton<AppInstallService>();
        services.AddSingleton<AiLinkService>();
        services.AddSingleton<AiLinkFlows>();
        services.AddHostedService<AiLinkPendingWorker>();
        services.AddSingleton(sp => new LinkAuthLimiter(sp.GetRequiredService<TimeProvider>()));
        return services;
    }
}
