using Base.Data;

namespace JulOS.Links;

/// <summary>The address of this installation as the owner set it (<c>site.address</c> in the base's <c>instance_settings</c>); null when none is set. The one read of it for the links: an install may never take over this address (<see cref="LinkRules.OwnOrigin"/>).</summary>
public static class SiteAddress
{
    public static async ValueTask<string?> ReadAsync(SqlTx tx, CancellationToken ct) =>
        (await tx.QueryAsync("select value #>> '{}' from instance_settings where key = 'site.address'", r => r.GetString(0), ct)).FirstOrDefault();
}
