using Base.Accounts;

namespace JulOS.Hub;

/// <summary>What a post under <c>/people</c> does to whom (<see cref="PeopleOwnerRule.StepOf"/>).</summary>
/// <param name="Target">The person the step names in its address, or null for a new person.</param>
/// <param name="GivesRole">The step sets a role (a new person, or the change of a role): the role is the form's field <c>role</c>.</param>
/// <param name="Kind">The last part of the address in lower case (<c>role</c>, <c>block</c>, <c>delete</c>, ...), empty for a new person.</param>
public sealed record PeopleStep(Guid? Target, bool GivesRole, string Kind = "");

/// <summary>
/// The owner rule of decisions 18 and 122 for the base's <c>/people</c> pages, in JulOS and in the sign-in service (decision 131, docs/SIGNIN-SERVICE.md): an administrator who is not the pinned owner (<see cref="IssuerOwner"/>) is never enough for the steps that hand
/// out or take the administrator's power. The centre and the strong rights of a link are guarded by their own services (the owner's alone); what is left to guard at these pages is the base role <c>admin</c> and the owner's own account. Pure; the middleware
/// (<c>PeopleOwnerGuard</c>) asks it for every post under <c>/people</c>.
/// <list type="bullet">
/// <item>Only the owner gives the role <c>admin</c> (a new person with it, or the change of a role to it).</item>
/// <item>Only the owner touches a person who is the owner or holds <c>admin</c> (the role, the block, the deletion, a new invitation, an approval or a refusal): another administrator is a person like any other at the owner's account.</item>
/// <item>Nobody takes the owner's account from the owner at these pages: the owner does not lower their own role (anything but <c>admin</c>), block or delete themself (decision 132). The pin moves only by the setting <c>oidc.owner</c>, never by a post here.</item>
/// <item>Everything else of the pages stays an administrator's: members and viewers are added, changed, blocked and deleted as in JulOS.</item>
/// </list>
/// </summary>
public static class PeopleOwnerRule
{
    private static readonly string[] OnPerson = ["role", "block", "unblock", "delete", "invite", "approve", "refuse"];

    /// <summary>The step a post to this path is, or null when the path is no step of the people pages that this rule guards (the page of a member's own invitation, <c>/people/invite</c>, gives no role and is none).</summary>
    public static PeopleStep? StepOf(string path)
    {
        var parts = path.Trim('/').Split('/');
        if (parts.Length == 2 && parts[0].Equals("people", StringComparison.OrdinalIgnoreCase) && parts[1].Equals("new", StringComparison.OrdinalIgnoreCase)) return new PeopleStep(null, true);
        if (parts.Length == 3 && parts[0].Equals("people", StringComparison.OrdinalIgnoreCase) && Guid.TryParse(parts[1], out var id) && OnPerson.Contains(parts[2], StringComparer.OrdinalIgnoreCase))
            return new PeopleStep(id, parts[2].Equals("role", StringComparison.OrdinalIgnoreCase), parts[2].ToLowerInvariant());
        return null;
    }

    /// <summary>
    /// Whether the step is refused: the owner (<paramref name="actorIsOwner"/>) may do all of it, except to their own account (<paramref name="targetIsActor"/>): not a role other than <c>admin</c>, no block, no deletion. Anybody else must not ask for the role <c>admin</c>
    /// and must not touch a person who is the owner or holds <c>admin</c> (<paramref name="targetIsPowerful"/>).
    /// </summary>
    public static bool Refuses(PeopleStep step, string? postedRole, bool actorIsOwner, bool targetIsPowerful, bool targetIsActor = false)
    {
        if (actorIsOwner)
        {
            if (!targetIsActor) return false;
            return step.Kind is "block" or "delete" || (step.Kind == "role" && !string.Equals(postedRole?.Trim(), Roles.Admin, StringComparison.OrdinalIgnoreCase));
        }
        if (step.GivesRole && string.Equals(postedRole?.Trim(), Roles.Admin, StringComparison.OrdinalIgnoreCase)) return true;
        return step.Target is not null && targetIsPowerful;
    }

    /// <summary>One statement: whether the person is the owner (first column) and whether they hold the role admin (second); no row for a person who is not there.</summary>
    public const string TargetSql = $"select coalesce(u.id = ({IssuerOwner.IdSql}), false), 'admin' = any(u.roles) from users u where u.id = $1";

    /// <summary>One statement: whether the person is the owner.</summary>
    public const string IsOwnerSql = $"select coalesce(({IssuerOwner.IdSql}) = $1, false)";
}
