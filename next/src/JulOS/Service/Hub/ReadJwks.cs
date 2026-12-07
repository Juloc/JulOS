using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>The public signing keys (<c>/oidc/jwks</c>): only the public parts, the active key and the retired ones as long as their tokens may be valid. Public: the apps read it without a session. Execute: see <see cref="ReadDiscovery"/>.</summary>
[NoTool("the sign-in centre is not a tool (TOOL-04)")]
public sealed class ReadJwks(IssuerCentre centre, IssuerKeys keys) : Service<None, IssuerPublicKey[]>
{
    public override ServiceInfo Info => ServiceInfo.Public(Op.Execute);

    protected override async ValueTask<Result<IssuerPublicKey[]>> Run(Call<None> c)
    {
        if (await centre.StateAsync(c.Ct) is not { Ready: true }) return Unavailable.Error;
        try { return (await keys.PublicKeysAsync(c.Ct)).ToArray(); }
        catch (IssuerKeysUnusableException) { return Unavailable.Error; }
    }
}
