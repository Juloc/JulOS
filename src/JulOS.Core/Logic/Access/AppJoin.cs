using Base.Accounts;
using Base.Data;
using JulOS.Hub;

namespace JulOS.Access;

/// <summary>The rule of asking to come into an app, pure: who may ask and who must wait. One rule for the page that shows the button and for the service that carries the ask out.</summary>
public static class AskRules
{
    /// <summary>A person whose request was turned away may ask again only after this long.</summary>
    public static readonly TimeSpan AskAgainAfter = TimeSpan.FromHours(24);

    /// <summary>At most this many asks per person and hour, whatever the answer (a limit, not a lock).</summary>
    public const int PerHour = 6;

    /// <summary>
    /// An app takes strangers when it is on, its mode is approval or open and it has a role to give that is not admin. The same test the registration page makes (<see cref="JoinHook"/>).
    /// </summary>
    public static bool Open(AppAccess app) => app.Enabled && RegistrationModes.Strangers(app.Registration) && RegistrationModes.DefaultRole(app.Roles, app.DefaultRole) is not null;

    /// <summary>
    /// A person who is signed in and has no role may ask for one in ANY app that is on and has a role to give that is not admin (the people app, owner's wish of 23 December 2026): asking gives nothing, the owner answers. Only in mode open does it give the role at once, as before.
    /// Strangers are not touched by this: registration takes them only where <see cref="Open"/> says.
    /// </summary>
    public static bool Askable(AppAccess app) => app.Enabled && RegistrationModes.DefaultRole(app.Roles, app.DefaultRole) is not null;

    public static AskState State(AskFacts f, DateTimeOffset now)
    {
        if (f.HasRole || !Askable(f.App)) return AskState.Closed;
        if (f.Waiting) return AskState.Waiting;
        return f.RefusedAt is { } at && now - at < AskAgainAfter ? AskState.Refused : AskState.CanAsk;
    }
}

/// <summary>
/// What happens when a person comes to an open app, by registering or, as an existing person, by asking (decision 29): in mode <c>open</c> the default role at once, in mode <c>approval</c> a request that waits for the owner. The ONE place that does it, inside the
/// transaction of the step that calls (the base's hook or the service of the ask); the caller has checked <see cref="AskRules.Open"/>. The history gets <c>access.registered</c> or <c>access.requested</c>.
/// </summary>
public sealed class AppJoin(AuditStore audit)
{
    public async ValueTask<AskResult> JoinAsync(SqlTx tx, Guid userId, string name, AppAccess app, CancellationToken ct)
    {
        if (RegistrationModes.Of(app.Registration) == RegistrationMode.Open)
        {
            var role = RegistrationModes.DefaultRole(app.Roles, app.DefaultRole)!;
            await AppRegistry.SetRoleAsync(tx, app.Id, userId, role, ct);
            await audit.AddAsync(tx, name, "access.registered", null, $"{app.Name} = {role}", ct);
            return AskResult.Joined;
        }
        await AccessStore.AddRequestAsync(tx, userId, app.Id, ct);
        await audit.AddAsync(tx, name, "access.requested", null, app.Name, ct);
        return AskResult.Waiting;
    }
}
