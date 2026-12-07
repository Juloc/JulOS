using JulOS.Backend.Logic;
using Npgsql;

namespace JulOS.Backend.Data;

public sealed record AppLink(Guid Id, string Origin, string Name, Guid? AiAppId, Guid? OidcAppId, DateTimeOffset LinkedAt, DateTimeOffset? RevokedAt, string ReturnUri = "", Guid? AiRemoteId = null, long? RemoteDaily = null, long? RemoteMonthly = null, long Generation = 1);

/// <summary>Was ein eingeloester Code liefert: die Verbindung, die Adresse von JulOS wie die App sie sah, und die Schluessel (JSON, nur jetzt im Klartext).</summary>
public sealed record AppLinkRedeemed(Guid LinkId, string HubBase, string PayloadJson);

public enum AppLinkRedeem { Ok, Invalid, Reused }

/// <summary>
/// Verbundene Apps (Tabellen app_links, app_link_codes; docs/SCOPE-HUB.md Teil e). Der Code kommt nur als Hash in die Datenbank, gilt 60 Sekunden und einmal. Die Schluessel, die der Austausch
/// liefert, liegen bis dahin mit dem Geheimnis des Servers verschluesselt in der Zeile (SecretBox, gebunden an die Verbindung) und werden beim Einloesen geleert.
/// </summary>
public sealed class AppLinkStore(NpgsqlDataSource db, SecretBox box, TimeProvider clock)
{
    private const string Columns = "id, origin, name, ai_app_id, oidc_app_id, linked_at, revoked_at, return_uri, ai_remote_id, remote_daily, remote_monthly, generation";

    private static AppLink Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.IsDBNull(4) ? null : r.GetGuid(4),
        r.GetFieldValue<DateTimeOffset>(5), r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6), r.GetString(7), r.IsDBNull(8) ? null : r.GetGuid(8),
        r.IsDBNull(9) ? null : r.GetInt64(9), r.IsDBNull(10) ? null : r.GetInt64(10), r.GetInt64(11));

    public bool CanSeal => box.Enabled;

    public async Task<AppLink?> FindByOriginAsync(string origin, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($"select {Columns} from app_links where lower(origin) = lower($1)", origin);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    /// <summary>All connected apps, by name (the levels of an agent per app list the ones a person holds a role in).</summary>
    public async Task<IReadOnlyList<AppLink>> ListAsync(CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($"select {Columns} from app_links order by lower(name)");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<AppLink>();
        while (await r.ReadAsync(ct)) list.Add(Read(r));
        return list;
    }

    public async Task<AppLink?> FindAsync(Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($"select {Columns} from app_links where id = $1", id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    /// <summary>The app whose key made the last install of this link, or null (made through the owner's page or never installed).</summary>
    public async Task<Guid?> InstalledByAsync(Guid linkId, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("select installed_by from app_links where id = $1", linkId);
        return await cmd.ExecuteScalarAsync(ct) is Guid g ? g : null;
    }

    public async Task SetInstalledByAsync(Guid linkId, Guid issuer, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update app_links set installed_by = $2 where id = $1", linkId, issuer);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<AppLink?> FindByAiAppAsync(Guid aiAppId, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($"select {Columns} from app_links where ai_app_id = $1", aiAppId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    /// <summary>Legt die Verbindung an oder setzt die Eintraege einer vorhandenen neu (Verbinden und erneut Verbinden); revoked_at wird dabei geleert.</summary>
    public async Task<AppLink> SaveAsync(string origin, string name, Guid? aiAppId, Guid? oidcAppId, string returnUri, Guid? aiRemoteId = null, CancellationToken ct = default, long? remoteDaily = null, long? remoteMonthly = null)
    {
        // remoteDaily/remoteMonthly: the limits of the entry in the AI app (it has no read call), kept here so a renewed entry gets the old limits back
        await using var cmd = db.Cmd($@"insert into app_links (origin, name, ai_app_id, oidc_app_id, linked_at, return_uri, ai_remote_id, remote_daily, remote_monthly, generation) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, 1)
            on conflict (lower(origin)) do update set name = excluded.name, ai_app_id = excluded.ai_app_id, oidc_app_id = excluded.oidc_app_id, linked_at = excluded.linked_at, return_uri = excluded.return_uri, ai_remote_id = excluded.ai_remote_id, remote_daily = excluded.remote_daily, remote_monthly = excluded.remote_monthly, revoked_at = null, installed_by = null, generation = app_links.generation + 1
            returning {Columns}", origin, name, aiAppId, oidcAppId, clock.GetUtcNow(), returnUri, aiRemoteId, remoteDaily, remoteMonthly);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return Read(r);
    }

    /// <summary>Stellt eine Verbindungszeile so wieder her, wie sie war (Rueckgaengig nach einem Fehler); null: die Zeile war neu und wird entfernt.</summary>
    public async Task RestoreAsync(Guid id, AppLink? before, CancellationToken ct = default)
    {
        if (before is null) { await using var del = db.Cmd("delete from app_links where id = $1", id); await del.ExecuteNonQueryAsync(ct); return; }
        await using var cmd = db.Cmd("update app_links set name = $2, ai_app_id = $3, oidc_app_id = $4, linked_at = $5, revoked_at = $6, return_uri = $7, ai_remote_id = $8, remote_daily = $9, remote_monthly = $10, generation = $11 where id = $1",
            id, before.Name, before.AiAppId, before.OidcAppId, before.LinkedAt, before.RevokedAt, before.ReturnUri, before.AiRemoteId, before.RemoteDaily, before.RemoteMonthly, before.Generation);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Raeumt auf: bei abgelaufenen Codes wird die verschluesselte Nutzlast geleert (sofort, nicht erst spaeter), die Zeilen ohne Nutzlast bleiben noch kurz stehen, damit eine zweite Vorlage
    /// erkannt wird. Wird bei jedem Laden der Seite und bei jedem Austausch aufgerufen.
    /// </summary>
    public async Task SweepAsync(CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        await using var cmd = db.Cmd("update app_link_codes set payload = null where payload is not null and expires_at <= $1", now);
        await cmd.ExecuteNonQueryAsync(ct);
        await using var del = db.Cmd("delete from app_link_codes where expires_at < $1", now - AppLinkRules.CodeRetention);
        await del.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Der Eintrag der App in der KI-App ist dort entfernt: die Spalte wird geleert.</summary>
    public async Task ClearRemoteAsync(Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update app_links set ai_remote_id = null where id = $1", id);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The entry of the app in the AI app was renewed during the same exchange: only the three columns change, not the generation, the installer or the dates.</summary>
    public async Task SetRemoteAsync(Guid id, Guid remoteId, long? daily, long? monthly, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update app_links set ai_remote_id = $2, remote_daily = $3, remote_monthly = $4 where id = $1", id, remoteId, daily, monthly);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task MarkRevokedAsync(Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update app_links set revoked_at = $2 where id = $1", id, clock.GetUtcNow());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Legt einen Code an (nur sein Hash). Alle fruehren Codes derselben Verbindung, auch eingeloeste, werden entfernt: ein alter Code kann die neuen Schluessel nie beruehren. payloadJson steht verschluesselt in der Zeile.
    /// </summary>
    public async Task IssueCodeAsync(Guid linkId, string codeHash, string challenge, string returnUri, string hubBase, string payloadJson, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var sealedPayload = box.Encrypt(payloadJson, linkId);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using (var del = conn.Cmd(tx, "delete from app_link_codes where link_id = $1 or expires_at < $2", linkId, now - AppLinkRules.CodeRetention)) await del.ExecuteNonQueryAsync(ct);
        await using (var ins = conn.Cmd(tx, "insert into app_link_codes (hash, link_id, challenge, return_uri, hub_base, payload, created_at, expires_at) values ($1, $2, $3, $4, $5, $6, $7, $8)",
            codeHash, linkId, challenge, returnUri, hubBase, sealedPayload, now, now + AppLinkRules.CodeLifetime)) await ins.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Loest einen Code ein, in einer Transaktion: die Zeile wird mit einem Update verbraucht (zwei gleichzeitige Vorlagen bekommen sie nicht beide). Stimmen Verifier oder Rueckkehr-Adresse nicht, bleibt der
    /// Code trotzdem verbraucht (wie bei der Anmelde-Zentrale). Reused: der Code war schon einmal erfolgreich eingeloest; linkId nennt dann, was zu widerrufen ist.
    /// </summary>
    /// <summary>Der Austausch hat keinen Schluessel geschaffen (beide behalten): eine zweite Vorlage dieses Codes widerruft nichts (CONTRACT-03).</summary>
    public async Task NoteNoKeyMadeAsync(string codeHash, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update app_link_codes set made_key = false where hash = $1", codeHash);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task<(AppLinkRedeem Result, AppLinkRedeemed? Redeemed, Guid? LinkId)> RedeemAsync(string codeHash, string? verifier, string? returnUri, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        Guid linkId; string challenge, ret, hubBase; byte[]? payload;
        await using (var cmd = conn.Cmd(tx, "update app_link_codes set used_at = $2 where hash = $1 and used_at is null and expires_at > $2 returning link_id, challenge, return_uri, hub_base, payload", codeHash, now))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct))
            {
                await r.DisposeAsync();
                await using var find = conn.Cmd(tx, "select link_id, delivered, challenge, return_uri, made_key from app_link_codes where hash = $1 and used_at is not null", codeHash);
                await using var fr = await find.ExecuteReaderAsync(ct);
                // Widerrufen wird nur mit Beweis: der Halter des Codes legt ihn mit Verifier und Rueckkehr-Adresse noch einmal vor. Wer nur den Code kennt, kann damit nichts widerrufen.
                if (await fr.ReadAsync(ct) && fr.GetBoolean(1) && fr.GetBoolean(4) && string.Equals(returnUri, fr.GetString(3), StringComparison.Ordinal) && AppLinkRules.VerifierMatches(verifier, fr.GetString(2)))
                    return (AppLinkRedeem.Reused, null, fr.GetGuid(0));
                return (AppLinkRedeem.Invalid, null, null);
            }
            linkId = r.GetGuid(0); challenge = r.GetString(1); ret = r.GetString(2); hubBase = r.GetString(3); payload = r.IsDBNull(4) ? null : r.GetFieldValue<byte[]>(4);
        }
        // ab hier ist der Code verbraucht, auch wenn er abgelehnt wird
        if (returnUri is null || !string.Equals(returnUri, ret, StringComparison.Ordinal) || !AppLinkRules.VerifierMatches(verifier, challenge) || payload is null || box.Decrypt(payload, linkId) is not { } json)
        {
            await using var wipe = conn.Cmd(tx, "update app_link_codes set payload = null where hash = $1", codeHash);
            await wipe.ExecuteNonQueryAsync(ct);
            await tx.CommitAsync(ct);
            return (AppLinkRedeem.Invalid, null, linkId);
        }
        await using (var done = conn.Cmd(tx, "update app_link_codes set delivered = true, payload = null where hash = $1", codeHash)) await done.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return (AppLinkRedeem.Ok, new AppLinkRedeemed(linkId, hubBase, json), linkId);
    }
}
