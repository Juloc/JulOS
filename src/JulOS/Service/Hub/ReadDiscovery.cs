using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// The address of the sign-in centre for the discovery document (<c>/.well-known/openid-configuration</c>), or the error that it is not set up. Public: an app reads it without a session, and it says nothing private (no version, no host of the machine).
/// Execute: the settings and the keys are read through the stores of the centre, which own their connections and cache (docs/DECISIONS.md, decision 11).
/// </summary>
[NoTool("the sign-in centre is not a tool (TOOL-04)")]
public sealed class ReadDiscovery(IssuerCentre centre, JulOS.Tools.ToolSettings tools, IssuerKeys keys) : Service<None, DiscoveryInfo>
{
    public override ServiceInfo Info => ServiceInfo.Public(Op.Execute);

    protected override async ValueTask<Result<DiscoveryInfo>> Run(Call<None> c) =>
        await centre.StateAsync(c.Ct) is { Ready: true, Issuer: { } issuer } ? new DiscoveryInfo(issuer, await tools.AiOriginAsync(c.Ct) is null ? null : JulOS.Tools.ToolRules.Azp, await keys.AlgorithmsAsync(c.Ct)) : Unavailable.Error;
}

/// <summary>What the discovery document says: the address of the centre, and the <c>azp</c> JulOS signs statements of the AI app with while an AI app is set (decision 113: the apps pin it for a call that carries the statement alone), else null; and the algorithms the ID tokens are signed with now (ES256, and RS256 once a client uses it).</summary>
public sealed record DiscoveryInfo(string Issuer, string? AiAzp, string[] Algorithms);
