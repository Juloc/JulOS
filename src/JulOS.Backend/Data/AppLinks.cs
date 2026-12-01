using JulOS.Backend.Logic;
using Npgsql;

namespace JulOS.Backend.Data;

public sealed record AppLink(Guid Id, string Origin, string Name, Guid? AiAppId, Guid? OidcAppId, DateTimeOffset LinkedAt, DateTimeOffset? RevokedAt);

/// <summary>Was ein eingeloester Code liefert: die Verbindung, die Adresse von JulOS wie die App sie sah, und die Schluessel (JSON, nur jetzt im Klartext).</summary>
public sealed record AppLinkRedeemed(Guid LinkId, string HubBase, string PayloadJson);

public enum AppLinkRedeem { Ok, Invalid, Reused }

/// <summary>
/// Verbundene Apps (Tabellen app_links, app_link_codes; docs/SCOPE-HUB.md Teil e). Der Code kommt nur als Hash in die Datenbank, gilt 60 Sekunden und einmal. Die Schluessel, die der Austausch
/// liefert, liegen bis dahin mit dem Geheimnis des Servers verschluesselt in der Zeile (SecretBox, gebunden an die Verbindung) und werden beim Einloesen geleert.
/// </summary>
public sealed class AppLinkStore(NpgsqlDataSource db, SecretBox box, TimeProvider clock)
{
    private const string Columns = "id, origin, name, ai_app_id, oidc_app_id, linked_at, revoked_at";

    private static AppLink Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.IsDBNull(4) ? null : r.GetGuid(4),
        r.GetFieldValue<DateTimeOffset>(5), r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6));

    public bool CanSeal => box.Enabled;

    public async Task<AppLink?> FindByOriginAsync(string origin, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($"select {Columns} from app_links where lower(origin) = lower($1)", origin);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    public async Task<AppLink?> FindAsync(Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($"select {Columns} from app_links where id = $1", id);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    public async Task<AppLink?> FindByAiAppAsync(Guid aiAppId, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($"select {Columns} from app_links where ai_app_id = $1", aiAppId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    /// <summary>Legt die Verbindung an oder setzt die Eintraege einer vorhandenen neu (Verbinden und erneut Verbinden); revoked_at wird dabei geleert.</summary>
    public async Task<AppLink> SaveAsync(string origin, string name, Guid? aiAppId, Guid? oidcAppId, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($@"insert into app_links (origin, name, ai_app_id, oidc_app_id, linked_at) values ($1, $2, $3, $4, $5)
            on conflict (lower(origin)) do update set name = excluded.name, ai_app_id = excluded.ai_app_id, oidc_app_id = excluded.oidc_app_id, linked_at = excluded.linked_at, revoked_at = null
            returning {Columns}", origin, name, aiAppId, oidcAppId, clock.GetUtcNow());
        await using var r = await cmd.ExecuteReaderAsync(ct);
        await r.ReadAsync(ct);
        return Read(r);
    }

    public async Task MarkRevokedAsync(Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update app_links set revoked_at = $2 where id = $1", id, clock.GetUtcNow());
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>
    /// Legt einen Code an (nur sein Hash). Frühere offene Codes derselben Verbindung gelten nicht mehr, alte Zeilen werden aufgeraeumt. payloadJson steht verschluesselt in der Zeile.
    /// </summary>
    public async Task IssueCodeAsync(Guid linkId, string codeHash, string challenge, string returnUri, string hubBase, string payloadJson, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        var sealedPayload = box.Encrypt(payloadJson, linkId);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using (var del = conn.Cmd(tx, "delete from app_link_codes where (link_id = $1 and used_at is null) or expires_at < $2", linkId, now - AppLinkRules.CodeRetention)) await del.ExecuteNonQueryAsync(ct);
        await using (var ins = conn.Cmd(tx, "insert into app_link_codes (hash, link_id, challenge, return_uri, hub_base, payload, created_at, expires_at) values ($1, $2, $3, $4, $5, $6, $7, $8)",
            codeHash, linkId, challenge, returnUri, hubBase, sealedPayload, now, now + AppLinkRules.CodeLifetime)) await ins.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Loest einen Code ein, in einer Transaktion: die Zeile wird mit einem Update verbraucht (zwei gleichzeitige Vorlagen bekommen sie nicht beide). Stimmen Verifier oder Rueckkehr-Adresse nicht, bleibt der
    /// Code trotzdem verbraucht (wie bei der Anmelde-Zentrale). Reused: der Code war schon einmal erfolgreich eingeloest; linkId nennt dann, was zu widerrufen ist.
    /// </summary>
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
                await using var find = conn.Cmd(tx, "select link_id, delivered from app_link_codes where hash = $1 and used_at is not null", codeHash);
                await using var fr = await find.ExecuteReaderAsync(ct);
                if (await fr.ReadAsync(ct) && fr.GetBoolean(1)) return (AppLinkRedeem.Reused, null, fr.GetGuid(0));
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
