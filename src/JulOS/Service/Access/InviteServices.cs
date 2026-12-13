using Base.Accounts;
using Base.Core;
using Base.Service;
using JulOS.Hub;

namespace JulOS.Access;

// The invitation of a person to apps (decision 28): the owner's, which gives any role the app offers and asks for a proof first, and a member's, which gives the default role of an app that lets members invite. Both are Execute services over the base's logic of the people,
// which owns its connections (SVC-01); the rules are in AppInvites, the one place.

/// <summary>The owner invites a person to one or more apps with the roles they choose. A dangerous step (AUTH-15: a role is access). The owner alone; another administrator of JulOS invites as any member does. The history gets <c>access.invite</c>.</summary>
[NoTool("the invitation of a person is not a tool (TOOL-04)")]
public sealed class InviteByOwner(AppInvites invites) : Service<InviteInput, InviteMade>
{
    public const string Purpose = "oidc.invite";

    public override ServiceInfo Info => new(Op.Execute, HubPermissions.Centre, Area.Admin) { StepUp = Purpose };

    protected override Error? Validate(InviteInput input)
    {
        var v = new Validator();
        v.Text("name", input.Name, 100);
        return v.Error;
    }

    protected override async ValueTask<Result<InviteMade>> Run(Call<InviteInput> c) =>
        await invites.CreateAsync(Identity.Of(c), c.Caller, true, c.In.Name, c.In.Roles, c.Client.Address, c.Ct);
}

/// <summary>A signed-in person invites somebody to an app that lets members invite and in which they have a role, with the default role of the app. At most five open invitations at a time. The history gets <c>access.invite</c>.</summary>
[NoTool("the invitation of a person is not a tool (TOOL-04)")]
public sealed class InviteByMember(AppInvites invites) : Service<InviteInput, InviteMade>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override Error? Validate(InviteInput input)
    {
        var v = new Validator();
        v.Text("name", input.Name, 100);
        return v.Error;
    }

    protected override async ValueTask<Result<InviteMade>> Run(Call<InviteInput> c) =>
        await invites.CreateAsync(Identity.Of(c), c.Caller, false, c.In.Name, c.In.Roles, c.Client.Address, c.Ct);
}

/// <summary>The session of the caller as the logic of the people knows it (the base's own <c>CallerIdentity</c> is internal; this is the same).</summary>
internal static class Identity
{
    public static SessionIdentity Of<T>(in Call<T> c) => new(c.UserId, c.Caller.Name, [c.Caller.Role], "", null, c.Caller.SessionId, c.Caller.ViaHub ? "hub" : null);
}
