using Base.Core;
using Base.Data;

namespace JulOS.Hub;

/// <summary>One permission of an app's declaration: its key and the roles that hold it.</summary>
public sealed record AppPermission(string Key, string[] Roles);

/// <summary>
/// The declaration of an app: its roles in order (most powerful first; stored as <c>oidc_apps.roles</c>) and its permissions with the roles that hold them (<c>oidc_app_permissions</c>). The scope <c>roles</c> reads it: the claim <c>role</c> is the person's role, the claim
/// <c>entitlements</c> is the keys of the permissions that name that role (<see cref="IssuerApps.RoleSetAsync"/>). Filling it from the app itself is a later step; <see cref="SetAsync"/> is the one place that writes it. It works inside the caller's transaction and never opens one (SVC-01).
/// </summary>
public static class AppDeclaration
{
    public const int MaxPermissions = 200;

    /// <summary>Checks a declaration: valid and distinct roles (at most <see cref="AppRules.MaxRoles"/>), valid and distinct permission keys, and only roles the declaration names. Gives the first problem, or null.</summary>
    public static Error? Check(string[] roles, IReadOnlyList<AppPermission> permissions)
    {
        if (roles.Length is 0 or > AppRules.MaxRoles || roles.Any(r => !IssuerRules.RoleOk(r)) || roles.Distinct().Count() != roles.Length) return Error.Invalid("hub.declaration_roles", "The roles are not valid.");
        if (permissions.Count > MaxPermissions || permissions.Any(p => !IssuerRules.PermissionOk(p.Key)) || permissions.Select(p => p.Key).Distinct().Count() != permissions.Count)
            return Error.Invalid("hub.declaration_permissions", "The permissions are not valid.");
        if (permissions.Any(p => p.Roles.Any(r => !roles.Contains(r)) || p.Roles.Distinct().Count() != p.Roles.Length)) return Error.Invalid("hub.declaration_permissions", "A permission names a role the app does not have.");
        return null;
    }

    /// <summary>
    /// Replaces the declaration of an app. A person whose role is no longer declared loses it and their sessions in the app end (the same as when the owner changes the roles: queued back-channel logout and refresh tokens revoked in the same transaction).
    /// Gives the people who lost a role, or an error with a code for a wrong declaration or <c>hub.app_missing</c>.
    /// </summary>
    public static async ValueTask<Result<IReadOnlyList<Guid>>> SetAsync(SqlTx tx, Guid appId, string[] roles, IReadOnlyList<AppPermission> permissions, DateTimeOffset now, CancellationToken ct)
    {
        if (Check(roles, permissions) is { } problem) return problem;
        if (await tx.ExecAsync("update oidc_apps set roles = $2 where id = $1", ct, appId, roles) == 0) return CentreErrors.AppMissing;
        var dropped = await tx.QueryAsync("delete from oidc_roles where app_id = $1 and not (role = any($2)) returning user_id", r => r.GetGuid(0), ct, appId, roles);
        foreach (var person in dropped) await AppRegistry.EndSessionsAsync(tx, appId, person, "role_removed", now, ct);
        await tx.ExecAsync("delete from oidc_app_permissions where app_id = $1", ct, appId);
        foreach (var p in permissions) await tx.ExecAsync("insert into oidc_app_permissions (app_id, key, roles) values ($1, $2, $3)", ct, appId, p.Key, p.Roles);
        return dropped;
    }
}
