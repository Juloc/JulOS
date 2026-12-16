using JulOS.Hub;

namespace JulOS.Tools;

/// <summary>
/// The answer of JulOS to <see cref="IAiAzp"/> (the seam of the sign-in code, docs/SIGNIN-SERVICE.md step 1): the discovery names <c>julos_ai_azp</c> (<see cref="ToolRules.Azp"/>) exactly while an AI app is set (decision 113, the setting <c>tools.ai_origin</c>).
/// </summary>
public sealed class ToolAiAzp(ToolSettings tools) : IAiAzp
{
    public async Task<string?> AzpAsync(CancellationToken ct) => await tools.AiOriginAsync(ct) is null ? null : ToolRules.Azp;
}
