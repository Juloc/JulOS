using Base.Accounts;
using Base.Data;
using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// The start page of the administration (moved from <c>GET /api/security/oidc</c> of the old JulOS): the apps with their sessions, the signing keys, the address of the centre, the owner, and whether the centre can work. Five statements in ONE batch. Only the owner of
/// the centre may read it (<see cref="CentreErrors.OwnerOnly"/>); no secret and no part of a key is read, but the sealed private part of the active key is opened once to see that this installation's key still fits it (a wrong key file is the one fault the page must show).
/// </summary>
[NoTool("the administration of the sign-in centre is not a tool (TOOL-04)")]
public sealed class ReadCentre(SecretBox box, OwnerMemory memory, JulOS.Desktop.DeskMemory desk) : Service<None, CentreView>
{
    public override ServiceInfo Info => new(Op.Read, HubPermissions.Centre, Area.Admin);

    protected override async ValueTask<Result<CentreView>> Run(Call<None> c)
    {
        var batch = c.Sql.Batch();
        var apps = batch.Add(AppRegistry.AppsSql + AppRegistry.OrderApps, AppRegistry.ReadApp);
        var keys = batch.Add("select kid, created_at, retired_at from oidc_keys order by created_at desc", r => new KeyView(r.GetString(0), r.Time(1), r.IsDBNull(2) ? null : r.Time(2)));
        var issuer = batch.Add("select value #>> '{}' from instance_settings where key = $1", r => r.GetString(0), IssuerSettings.Key);
        var active = batch.Add("select id, private_sealed from oidc_keys where retired_at is null", r => (Id: r.GetGuid(0), Sealed: r.IsDBNull(1) ? null : r.GetFieldValue<byte[]>(1)));
        var owner = batch.Add($"select id, name from users where id = ({IssuerOwner.IdSql})", r => (Id: r.GetGuid(0), Name: r.GetString(1)));
        await batch.RunAsync(c.Ct);

        memory.Set(owner.Items.Count == 0 ? null : owner.Items[0].Id);          // what the menu knows of the owner is corrected by every read of the centre
        if (owner.Items.Count == 0 || owner.Items[0].Id != c.UserId) return CentreErrors.OwnerOnly;
        var address = issuer.Items.Count > 0 ? IssuerRules.CheckIssuer(issuer.Items[0]).Issuer : null;
        var problem = active.Items.Any(k => k.Sealed is not null && box.Decrypt(k.Sealed, k.Id) is null);
        return new CentreView(address is not null && !problem, problem, address, owner.Items[0].Name, [.. apps.Items.Select(a => a with { Name = desk.NameOf(a.Id, a.Name, c.Caller) })], keys.Items);
    }
}
