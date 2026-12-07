using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// The address of the sign-in centre for the discovery document (<c>/.well-known/openid-configuration</c>), or the error that it is not set up. Public: an app reads it without a session, and it says nothing private (no version, no host of the machine).
/// Execute: the settings and the keys are read through the stores of the centre, which own their connections and cache (docs/DECISIONS.md, decision 11).
/// </summary>
[NoTool("the sign-in centre is not a tool (TOOL-04)")]
public sealed class ReadDiscovery(IssuerCentre centre) : Service<None, string>
{
    public override ServiceInfo Info => ServiceInfo.Public(Op.Execute);

    protected override async ValueTask<Result<string>> Run(Call<None> c) =>
        await centre.StateAsync(c.Ct) is { Ready: true, Issuer: { } issuer } ? issuer : Unavailable.Error;
}
