using JulOS.Backend.Logic;
using Npgsql;

namespace JulOS.Backend.Data;

/// <summary>Eine verbundene App mit dem Recht notify, wie die Einstellungen sie zeigen.</summary>
public sealed record NotifyApp(Guid AiAppId, string Name, string Origin, string Choice);

/// <summary>Meldungen von Apps (docs/SCOPE-HUB.md Teil d): wer eine Meldung bekommen darf und was jede Person je App gewaehlt hat.</summary>
public sealed class AppNotifyStore(NpgsqlDataSource db)
{
    /// <summary>Die Personen mit einer Rolle in DIESER App (Anmelde-Zentrale): alle mit der Rolle oder genau eine Person (die dann eine Rolle haben muss).</summary>
    public async Task<IReadOnlyList<Guid>> RecipientsAsync(Guid oidcAppId, Guid? person, string? role, CancellationToken ct = default)
    {
        await using var cmd = person is { } p
            ? db.Cmd("select user_id from oidc_roles where app_id = $1 and user_id = $2", oidcAppId, p)
            : db.Cmd("select user_id from oidc_roles where app_id = $1 and role = $2 order by user_id limit $3", oidcAppId, role!, NotifyRules.MaxRecipients);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<Guid>();
        while (await r.ReadAsync(ct)) list.Add(r.GetGuid(0));
        return list;
    }

    /// <summary>Wer von den Personen "von der App selbst" gewaehlt hat (alle anderen bekommen es ueber JulOS).</summary>
    public async Task<HashSet<Guid>> AppChoosersAsync(Guid aiAppId, IReadOnlyCollection<Guid> users, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("select user_id from app_notify_choice where ai_app_id = $1 and choice = 'app' and user_id = any($2)", aiAppId, users.ToArray());
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var set = new HashSet<Guid>();
        while (await r.ReadAsync(ct)) set.Add(r.GetGuid(0));
        return set;
    }

    /// <summary>Die Apps mit dem Recht notify (nicht entkoppelt) und die Wahl dieser Person.</summary>
    public async Task<IReadOnlyList<NotifyApp>> AppsAsync(Guid userId, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd(@"select a.id, l.name, l.origin, coalesce(c.choice, 'hub')
            from app_links l join ai_apps a on a.id = l.ai_app_id
            left join app_notify_choice c on c.ai_app_id = a.id and c.user_id = $1
            where 'notify' = any(a.scopes) and l.revoked_at is null and a.active
            order by lower(l.name)", userId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<NotifyApp>();
        while (await r.ReadAsync(ct)) list.Add(new NotifyApp(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3)));
        return list;
    }

    /// <summary>Die Wahl setzen; "hub" ist die Vorgabe und loescht die Zeile. False, wenn die App nicht (mehr) das Recht notify hat.</summary>
    public async Task<bool> SetChoiceAsync(Guid userId, Guid aiAppId, string choice, CancellationToken ct = default)
    {
        await using (var check = db.Cmd("select 1 from ai_apps where id = $1 and 'notify' = any(scopes)", aiAppId))
            if (await check.ExecuteScalarAsync(ct) is null) return false;
        await using var cmd = choice == "hub"
            ? db.Cmd("delete from app_notify_choice where user_id = $1 and ai_app_id = $2", userId, aiAppId)
            : db.Cmd("insert into app_notify_choice (user_id, ai_app_id, choice) values ($1, $2, $3) on conflict (user_id, ai_app_id) do update set choice = excluded.choice", userId, aiAppId, choice);
        await cmd.ExecuteNonQueryAsync(ct);
        return true;
    }
}
