using Base.Data;

namespace JulOS.Hub;

/// <summary>The address of the centre read inside a write (a check that depends on it, <see cref="AppRules.BackchannelAgainstIssuer"/>): the valid address or null.</summary>
internal static class IssuerAddress
{
    public static async ValueTask<string?> ReadAsync(SqlTx tx, CancellationToken ct)
    {
        var raw = (await tx.QueryAsync("select value #>> '{}' from instance_settings where key = $1", r => r.GetString(0), ct, IssuerSettings.Key)).FirstOrDefault();
        return IssuerRules.CheckIssuer(raw).Issuer;
    }
}
