using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>The name of an active app for its public <c>client_id</c>, for the page "no access" (it says which app the person has no role in). The client id is public (it stands in every authorize address), so the name tells nothing new. Public. Execute: see <see cref="ReadDiscovery"/>.</summary>
[NoTool("the sign-in centre is not a tool (TOOL-04)")]
public sealed class ReadAppName(IssuerApps apps) : Service<string?, string>
{
    public override ServiceInfo Info => ServiceInfo.Public(Op.Execute);

    protected override async ValueTask<Result<string>> Run(Call<string?> c) =>
        await apps.FindByClientIdAsync(c.In, c.Ct) is { Enabled: true } app ? app.Name : Error.NotFound();
}
