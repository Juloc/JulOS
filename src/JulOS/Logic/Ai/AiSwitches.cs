using Base.Data;
using Base.Web.Desk;
using JulOS.Desktop;
using JulOS.Hub;
using Npgsql;

namespace JulOS.Ai;

/// <summary>
/// The linked apps of ONE person and the orders to them (base decision 1064). The list is the person's desk without the apps that are not linked: a live link (its key not revoked), an enabled sign-in client and a role for them (the owner: every one).
/// The values stay in the apps; JulOS keeps no copy. The statements are its own (the calls go to other servers, inside no transaction, SVC-01).
/// </summary>
public sealed class AiSwitches(NpgsqlDataSource db, AiChoiceCaller caller, DeskMemory desk)
{
    private const string Apps = """
        select a.id, a.name, c.origin, a.client_id, a.id_token_signed_response_alg, a.backchannel_private, l.app_id
        from app_links l join connected_apps c on c.id = l.connected_app_id join oidc_apps a on a.id = l.oidc_app_id
        where a.enabled and c.key_hash is not null and c.revoked_at is null
          and ($1 = (
        """ + IssuerOwner.IdSql + """
        ) or exists (select 1 from oidc_roles r where r.app_id = a.id and r.user_id = $1 and r.role = any(a.roles)))
        order by lower(a.name), a.id
        """;

    public async Task<IReadOnlyList<AiApp>> AppsAsync(Base.Service.Caller who, CancellationToken ct)
    {
        var rows = await db.QueryAsync(Apps, r => (Id: r.GetGuid(0), Name: r.GetString(1), Origin: r.GetString(2), Client: r.GetString(3), Alg: r.GetString(4), Private: r.GetBoolean(5), LinkId: r.IsDBNull(6) ? null : r.GetString(6)), ct, who.UserId);
        var tiles = desk.AppsFor(who);
        var seen = new HashSet<Guid>();
        return [.. rows.Where(r => seen.Add(r.Id)).Select(r =>
        {
            var tile = tiles.FirstOrDefault(t => t.Id == r.Id.ToString("D"));
            var picture = tile?.ImageHref ?? FamilyPictures.For(r.LinkId, r.Origin + "/") ?? DeskPaths.Icon(r.Id.ToString("D"));
            return new AiApp(r.Id, tile?.Name ?? desk.NameOf(r.Id, r.Name, who), picture, r.Origin, r.Client, r.Alg, r.Private, r.LinkId == AiPaths.SingleAppId);
        })];
    }

    /// <summary>Sends every order at once and gives each app's answer. A person with no id at the apps has no account anywhere: nothing is sent.</summary>
    public async Task<IReadOnlyList<AiReply>> SendAsync(Guid person, IReadOnlyList<(AiApp App, AiPress Order)> orders, CancellationToken ct)
    {
        var issuer = IssuerRules.CheckIssuer(await db.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = $1", ct, IssuerSettings.Key)).Issuer;
        var sub = await db.ScalarAsync<Guid?>(PersonSubs.OfSql, ct, person);
        return await Task.WhenAll(orders.Select(async o =>
        {
            var answer = sub is not { } s ? AiAnswer.Never : issuer is null ? AiAnswer.Silent : await caller.AskAsync(o.App, issuer, s, o.Order, ct);
            var set = o.Order.Enabled is not null || o.Order.Tools is not null;
            return new AiReply(o.App.Id, answer, set && answer.Sight != AiSight.Ok);
        }));
    }
}
