using System.Reflection;
using Base.Accounts;
using Base.Service;
using JulOS.Access;
using JulOS.Hosts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace JulOS.Hub;

/// <summary>
/// What a program that signs people in adds to the host: JulOS itself and <c>JulOS.SignIn</c> call it after <c>AddBase</c> and get the same sign-in code (docs/SIGNIN-SERVICE.md, step 1).
/// The base finds the services of ONE assembly, the app's own (<c>BaseAppOptions.Assembly</c>); the sign-in code lives in this one, so <see cref="AddSignIn"/> registers its services the way the base does for the app's.
/// Pages, texts, files and migrations are still the program's own: a page of this library is an abstract class and the program declares the class that is found (<c>ProgramParts/SignInPages.cs</c>, compiled into both programs).
/// </summary>
public static class SignInParts
{
    /// <summary>The assembly of the shared sign-in code.</summary>
    public static Assembly Assembly => typeof(SignInParts).Assembly;

    /// <summary>
    /// The services of this library (every class derived from <c>Service&lt;,&gt;</c>, as the base registers the app's), the stores of the issuer and of the ways into an app, the one HTTP client for the apps, the delivery of logouts and its worker, the hook that writes
    /// the roles of a person who joins, the limit by count of the asks and its sweep. The seams that JulOS answers by itself (<see cref="IAiAzp"/>) get the answer of a program with no tools unless the program registered its own first (<c>TryAdd</c>).
    /// </summary>
    public static IServiceCollection AddSignIn(this IServiceCollection services)
    {
        foreach (var type in Assembly.GetTypes().Where(IsService))
        {
            services.AddSingleton(type);
            services.AddSingleton(sp => (IService)sp.GetRequiredService(type));
        }
        services.AddSingleton<IssuerSettings>();
        services.AddSingleton<IssuerKeys>();
        services.AddSingleton<IssuerApps>();
        services.AddSingleton<IssuerFlow>();
        services.AddSingleton<TokenMint>();
        services.AddSingleton<IssuerCentre>();
        services.AddSingleton<ToolSigner>();
        services.TryAddSingleton<IssuerHttp>();          // a test registers its own first, to reach a stand-in for the app
        services.AddSingleton<LogoutDelivery>();
        services.AddHostedService<IssuerLogoutWorker>();
        services.TryAddSingleton<IAiAzp, NoAiAzp>();
        services.AddSingleton<Hits>();
        services.AddHostedService<HitsSweepWorker>();          // the counters forget old keys; ONE registration, for both programs
        services.AddSingleton<AccessStore>();
        services.AddSingleton<AppInvites>();
        services.AddSingleton<AppJoin>();
        services.AddSingleton<IRegistrationHook, JoinHook>();
        return services;
    }

    /// <summary>The same test as the base's: a concrete class derived from <c>Service&lt;TIn, TOut&gt;</c>.</summary>
    private static bool IsService(Type t)
    {
        if (t.IsAbstract || t.IsInterface) return false;
        for (var b = t.BaseType; b is not null; b = b.BaseType)
            if (b.IsGenericType && b.GetGenericTypeDefinition() == typeof(Service<,>)) return true;
        return false;
    }

    /// <summary>What the start of a program does for the sign-in code: the registration policy of the base is derived from the apps' modes (a program with a database that has no account yet does it too).</summary>
    public static async Task StartAsync(IServiceProvider services, CancellationToken ct = default) =>
        await services.GetRequiredService<AccessStore>().ApplyAsync(services.GetRequiredService<RegistrationPolicy>(), ct);
}
