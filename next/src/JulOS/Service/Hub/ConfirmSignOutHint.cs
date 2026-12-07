using Base.Accounts;
using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// Does the hint belong to the session that is about to be ended? Its <c>sid</c> must be the one THIS session of JulOS gave THAT app, and the person must be the same. An old or foreign token of the same person is not enough: then a page asks first
/// (an outside page must not be able to sign somebody out silently). Moved from the end-session endpoint of the old JulOS. Execute: see <see cref="ReadDiscovery"/>.
/// </summary>
[NoTool("the sign-in centre is not a tool (TOOL-04)")]
public sealed class ConfirmSignOutHint(IssuerFlow flow) : Service<SignOutHint, bool>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<bool>> Run(Call<SignOutHint> c) =>
        c.In is { Sid: { Length: > 0 } sid } hint && Guid.TryParse(hint.Sub, out var sub)
        && await flow.SubOfAsync(c.UserId, c.Ct) == sub
        && string.Equals(await flow.GrantSidAsync(c.Caller.SessionId, hint.App.Id, c.Ct), sid, StringComparison.Ordinal);
}
