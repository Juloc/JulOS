using Base.Accounts;
using Base.Core;
using Base.Data;
using JulOS.Hub;

namespace JulOS.Access;

/// <summary>
/// What JulOS does when a person comes into it (decision 29; the hook of the base, AUTH-11): it writes the roles in the apps, in the transaction of the step that makes the person, so the person and the roles stand or fall together.
/// <list type="bullet">
/// <item>An invitation finished: the roles the invitation was made for (<c>app_invites</c>) go to <c>oidc_roles</c>, exactly those and for apps that still offer the role. An invitation whose roles no app offers any more (the owner changed the roles after it was made) is refused as well, with its own text; when only some roles are gone the others are given and the history keeps a line for each gone one (<c>access.invite_outdated</c>). An invitation that was not made for anything and not by an administrator (the base's own invitation by a member, which cannot say an app) is refused: it would make a person without a place.</item>
/// <item>A registration finished: the page named an app (<c>/register?for=&lt;client id&gt;</c>). In mode <c>open</c> the person gets the default role of that app at once; in mode <c>approval</c> a request is made that waits for the owner. Any other mode, a blocked or unknown app or none named: no registration (asked before the first step, and again here).</item>
/// <item>An approval by the base's page: nothing. The roles are the owner's to give, on the page of the app (decision 29).</item>
/// </list>
/// </summary>
public sealed class JoinHook(AccessStore store, AppJoin join, AuditStore audit) : IRegistrationHook
{
    /// <summary>One answer for every way a registration is not possible, so a visitor learns nothing of which app exists or how it is set (AUTH-08).</summary>
    private static readonly Error Closed = Error.NotFound("register.closed", "Registration is not open.");

    private static readonly Error Outdated = Error.Conflict("access.invite_outdated", "This invitation is out of date: the roles it was made for do not exist any more.");

    private static readonly Error NoApp = Error.Conflict("access.invite_no_app", "This invitation is not for an app.");

    public async ValueTask<Error?> CanRegisterAsync(string? hint, CancellationToken ct) =>
        await store.FindByHintAsync(hint, ct) is { } app && AskRules.Open(app) ? null : Closed;

    public async ValueTask<Error?> JoinedAsync(SqlTx tx, PersonJoined joined, CancellationToken ct)
    {
        switch (joined.Kind)
        {
            case JoinKind.InviteFinished: return await InvitedAsync(tx, joined, ct);
            case JoinKind.Registered: return await RegisteredAsync(tx, joined, ct);
            default: return null;
        }
    }

    private async ValueTask<Error?> InvitedAsync(SqlTx tx, PersonJoined joined, CancellationToken ct)
    {
        var invited = await AccessStore.InvitedAsync(tx, joined.UserId, ct);
        if (invited.Count == 0)
        {
            var byAdmin = joined.InvitedBy is { } by && (await tx.QueryAsync("select true from users where lower(name) = lower($1) and 'admin' = any(roles)", r => r.GetBoolean(0), ct, by)).Count > 0;
            return byAdmin ? null : NoApp;
        }
        var given = 0;
        foreach (var (appId, role) in invited)
        {
            if (await AccessStore.AppAsync(tx, appId, ct) is not { } app) continue;
            if (!app.Roles.Contains(role))
            {
                // the app dropped the role after the invitation was made: nothing is given for it, and the history says so (the owner can give a role on the page of the app)
                await audit.AddAsync(tx, joined.Name, "access.invite_outdated", null, $"{app.Name} = {role}", ct);
                continue;
            }
            given++;
            if (await AppRegistry.SetRoleAsync(tx, appId, joined.UserId, role, ct)) await audit.AddAsync(tx, joined.Name, "access.joined", null, $"{app.Name} = {role}", ct);
        }
        // an invitation for roles that the apps no longer offer would make a person without a place: it is refused (the transaction makes nobody) and the person asks for a new one
        if (given == 0) return Outdated;
        await AccessStore.ForgetInviteAsync(tx, joined.UserId, ct);
        return null;
    }

    private async ValueTask<Error?> RegisteredAsync(SqlTx tx, PersonJoined joined, CancellationToken ct)
    {
        var app = joined.Hint is { Length: > 0 } hint && IssuerRules.LooksLikeClientId(hint) ? (await tx.QueryAsync($"{AccessStore.AppSql} where client_id = $1", AccessStore.ReadApp, ct, hint)).FirstOrDefault() : null;
        if (app is null || !AskRules.Open(app)) return Closed;
        await join.JoinAsync(tx, joined.UserId, joined.Name, app, ct);
        return null;
    }
}
