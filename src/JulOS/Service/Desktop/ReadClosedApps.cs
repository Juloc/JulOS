using Base.Core;
using Base.Service;

namespace JulOS.Desktop;

/// <summary>The sign-in clients of the apps the desk on this browser keeps closed.</summary>
public sealed record ClosedApps(IReadOnlyList<Guid> Apps);

/// <summary>
/// Which apps have not yet taken the sign-out of ANOTHER person who was signed in on this browser (several accounts, base decision 1156): until they do, the desk opens none of them, or the person would see the other one's data.
/// The browser is named by its mark; the condition is that of <c>IssuerFlow.ClosedAppsAsync</c>.
/// </summary>
[NoTool("the desk's own check, nothing to call (TOOL-04)")]
public sealed class ReadClosedApps : Service<None, ClosedApps>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<ClosedApps>> Run(Call<None> c) =>
        c.Client.Device is not { } browser ? new ClosedApps([])
            : new ClosedApps(await c.Sql.QueryAsync(JulOS.Hub.IssuerFlow.ClosedSql, r => r.GetGuid(0), c.Ct, browser, c.UserId));
}
