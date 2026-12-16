using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// The address of the sign-in centre for the discovery document (<c>/.well-known/openid-configuration</c>), or the error that it is not set up. Public: an app reads it without a session, and it says nothing private (no version, no host of the machine).
/// Execute: the settings and the keys are read through the stores of the centre, which own their connections and cache (docs/DECISIONS.md, decision 11).
/// </summary>
[NoTool("the sign-in centre is not a tool (TOOL-04)")]
public sealed class ReadDiscovery(IssuerCentre centre, IAiAzp aiAzp, IssuerKeys keys) : Service<None, DiscoveryInfo>
{
    public override ServiceInfo Info => ServiceInfo.Public(Op.Execute);

    protected override async ValueTask<Result<DiscoveryInfo>> Run(Call<None> c) =>
        await centre.StateAsync(c.Ct) is { Ready: true, Issuer: { } issuer } ? new DiscoveryInfo(issuer, await aiAzp.AzpAsync(c.Ct), await keys.AlgorithmsAsync(c.Ct)) : Unavailable.Error;
}

/// <summary>
/// The <c>azp</c> that JulOS signs statements of the AI app with while an AI app is set (decision 113), or null: the one thing the discovery document says that belongs to JulOS's tools, not to signing in. JulOS answers it from its setting
/// <c>tools.ai_origin</c> (<c>ToolAiAzp</c>); a program with no tools (<c>JulOS.SignIn</c> at first) uses <see cref="NoAiAzp"/>, and the later steps give it the real answer (docs/SIGNIN-SERVICE.md, step 1).
/// </summary>
public interface IAiAzp
{
    Task<string?> AzpAsync(CancellationToken ct);
}

/// <summary>No AI app is known here: the discovery names no <c>julos_ai_azp</c>.</summary>
public sealed class NoAiAzp : IAiAzp
{
    public Task<string?> AzpAsync(CancellationToken ct) => Task.FromResult<string?>(null);
}

/// <summary>What the discovery document says: the address of the centre, and the <c>azp</c> JulOS signs statements of the AI app with while an AI app is set (decision 113: the apps pin it for a call that carries the statement alone), else null; and the algorithms the ID tokens are signed with now (ES256, and RS256 once a client uses it).</summary>
public sealed record DiscoveryInfo(string Issuer, string? AiAzp, string[] Algorithms);
