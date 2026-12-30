using System.Reflection;
using Base.Accounts;
using JulOS.Access;
using JulOS.Hosts;
using Microsoft.Extensions.DependencyInjection.Extensions;

namespace JulOS.Hub;

/// <summary>
/// What a program that signs people in adds to the host: JulOS itself and <c>JulOS.SignIn</c> call it after <c>AddBase</c> and get the same sign-in code (docs/SIGNIN-SERVICE.md, step 1).
/// The base finds the services of the part (this assembly); <see cref="AddSignIn"/> registers what the base does not scan: the stores, the hook, the workers.
/// Pages and texts are found by the base as a part (<c>BaseAppOptions.PartAssemblies</c>, decision 791); migrations are still named by the program.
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
        services.AddSingleton<IssuerSettings>();
        services.AddSingleton<IssuerKeys>();
        services.AddSingleton<IssuerApps>();
        services.AddSingleton<IssuerFlow>();
        services.AddSingleton<IAccountSwitch, EndAppSessionsOfAccount>();          // after AddBase: it replaces the base's own, which does nothing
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
        services.AddSingleton<IAccessEnding, TellAppsAccessOver>();          // a block or a delete is told to the apps (access_ended)
        return services;
    }

    /// <summary>What the start of a program does for the sign-in code: the registration policy of the base is derived from the apps' modes (a program with a database that has no account yet does it too).</summary>
    public static async Task StartAsync(IServiceProvider services, CancellationToken ct = default) =>
        await services.GetRequiredService<AccessStore>().ApplyAsync(services.GetRequiredService<RegistrationPolicy>(), ct);
}
