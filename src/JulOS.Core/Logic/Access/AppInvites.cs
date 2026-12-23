using Base.Accounts;
using Base.Core;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Access;

/// <summary>
/// An invitation to one or more apps (decision 28): the base makes the person and the link (<see cref="PeopleService.CreateAsync"/>, the same as the people page of the administrators), this records what it is for (<c>app_invites</c>), and the hook of the base
/// (<see cref="JoinHook"/>) writes the roles when the person finishes the invitation, in the transaction of that step. A person made and not written for is taken away again, so no invitation is left that is for nothing. The checks stand here once, for the owner and for a member:
/// the owner invites with any role an app offers, a member only to an app that lets members invite and in which they have a role, with its default role, and at most <see cref="InviteStoreLimit"/> invitations of theirs are open at a time (as in the base's own invitation by a member).
/// </summary>
public sealed class AppInvites(PeopleService people, InviteStore invites, AccessStore store, AuditStore audit)
{
    public const int InviteStoreLimit = RegistrationService.MemberInvites;

    private static readonly Error PickApp = Error.Invalid("access.pick_app", "Choose a role in at least one app.");
    private static readonly Error NotAllowed = Error.Invalid("access.role_not_allowed", "This role in this app is not yours to give.");

    /// <param name="actor">The person who invites, as the logic of the base knows them.</param>
    /// <param name="caller">The same person as the caller of the service (the base deletes a person only for a caller).</param>
    /// <param name="owner">What the service decided: the owner's way (any role) or a member's.</param>
    public async Task<Result<InviteMade>> CreateAsync(SessionIdentity actor, Caller caller, bool owner, string? name, IReadOnlyList<(Guid AppId, string Role)> wanted, string ip, CancellationToken ct)
    {
        var choices = await store.ChoicesAsync(actor.UserId, ct);
        if (choices.Owner != owner) return Error.Forbidden("access.invite_not_yours", "This invitation is not yours to make.");
        if (wanted.Count == 0) return PickApp;
        if (!AccessRules.Allowed(choices, wanted)) return NotAllowed;
        if (!owner && !actor.Has(Roles.Admin) && await invites.CountOpenByAsync(actor.UserName, ct) >= InviteStoreLimit) return Error.TooMany(600);

        var made = await people.CreateAsync(actor, name, "member", ip, ct);
        if (!made.Ok) return made.Error!;
        try { await store.SaveInviteAsync(made.Value.Person.Id, wanted, ct); }
        catch
        {
            await people.DeleteAsync(caller, made.Value.Person.Id, ip, CancellationToken.None);          // not for anything: no person and no link remain
            throw;
        }
        await audit.AddAsync(actor.UserName, "access.invite", ip, $"{made.Value.Person.Name}: " + string.Join(", ", wanted.Select(w => $"{choices.Apps.First(a => a.AppId == w.AppId).Name} = {w.Role}")), ct);
        return new InviteMade(made.Value.Person.Name, made.Value.Invite.Token, made.Value.Invite.ExpiresAt) { PersonId = made.Value.Person.Id };
    }
}
