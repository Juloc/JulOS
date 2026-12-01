using JulOS.Backend.Data;

namespace JulOS.Frontend.Link;

internal static class AppLinkSetup
{
    /// <summary>Verbinden einer App durch einmaliges Anmelden (docs/SCOPE-HUB.md Teil e): Speicher, Dienst und die Sperre fuer falsche Vorlagen.</summary>
    public static IServiceCollection AddAppLink(this IServiceCollection services)
    {
        // JSON ohne Reflection: die Typen stehen in LinkJson (die Tests laufen mit Reflection und merken ein Fehlen nicht: AppLinkTests)
        services.ConfigureHttpJsonOptions(o => o.SerializerOptions.TypeInfoResolverChain.Add(LinkJson.Default));
        services.AddSingleton<AppLinkStore>();
        services.AddSingleton<AppLinkService>();
        services.AddSingleton<AiLinkService>();
        services.AddSingleton<AiLinkFlows>();
        services.AddHostedService<AiLinkPendingWorker>();
        services.AddSingleton(sp => new LinkAuthLimiter(sp.GetRequiredService<TimeProvider>()));
        return services;
    }
}
