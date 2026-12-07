namespace JulOS.Hub;

/// <summary>Whether the sign-in centre can work now: it needs its address (<see cref="IssuerSettings"/>) and a signing key that can be opened (<see cref="IssuerKeys"/>). One answer for every service of the centre.</summary>
public sealed class IssuerCentre(IssuerSettings settings, IssuerKeys keys)
{
    public async Task<IssuerState> StateAsync(CancellationToken ct = default) => new(await settings.GetAsync(ct), await keys.UnusableAsync(ct));
}
