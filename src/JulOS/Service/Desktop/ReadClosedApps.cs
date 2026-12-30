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

/// <summary>The person the desk names to the apps (the hub's <c>sub</c>), only while this browser holds another account: null otherwise.</summary>
public sealed record DeskPerson(string? Sub);

/// <summary>Whether the kept cookie holds another account (checked as for a switch), and then this person's <c>sub</c> (base decision 1156, <c>desk_as</c>).</summary>
[NoTool("the desk's own check, nothing to call (TOOL-04)")]
public sealed class ReadDeskPerson(Base.Accounts.KeptSessions kept, JulOS.Hub.IssuerFlow flow) : Service<string[], DeskPerson>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<DeskPerson>> Run(Call<string[]> c)
    {
        var others = (await kept.ReadAsync(c.In, c.Ct)).Any(a => a.UserId != c.UserId);
        return new DeskPerson(others ? (await flow.SubOfAsync(c.UserId, c.Ct)).ToString() : null);
    }
}
