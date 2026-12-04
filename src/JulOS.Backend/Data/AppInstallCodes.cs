using JulOS.Backend.Logic;
using Npgsql;

namespace JulOS.Backend.Data;

public enum InstallRedeem { Ok, Invalid, Reused }

/// <summary>Install codes (table app_install_codes, docs/SCOPE-HUB.md "5.2 install link"). Only the hash of a code is stored.</summary>
public sealed class AppInstallStore(NpgsqlDataSource db, TimeProvider clock)
{
    /// <summary>Stores a code (its hash) for an origin; unused older codes of that origin are removed, so only the newest one works.</summary>
    public async Task IssueAsync(string codeHash, string origin, string requestJson, Guid issuedBy, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using (var del = conn.Cmd(tx, "delete from app_install_codes where (lower(origin) = lower($1) and used_at is null) or expires_at < $2", origin, now - AppInstallRules.CodeRetention)) await del.ExecuteNonQueryAsync(ct);
        await using (var ins = conn.Cmd(tx, "insert into app_install_codes (hash, origin, request, issued_by, created_at, expires_at) values ($1, $2, $3, $4, $5, $6)",
            codeHash, origin, requestJson, issuedBy, now, now + AppInstallRules.CodeLifetime)) await ins.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
    }

    /// <summary>
    /// Uses the code up with one update (two parallel tries cannot both get it). The origin must match; a wrong origin burns the code anyway. Reused: the code was exchanged before and the caller
    /// proves it by the right origin; linkId then names what to revoke.
    /// </summary>
    public async Task<(InstallRedeem Result, string? RequestJson, Guid? LinkId, Guid? IssuedBy)> RedeemAsync(string codeHash, string origin, CancellationToken ct = default)
    {
        var now = clock.GetUtcNow();
        await using (var cmd = db.Cmd("""
            update app_install_codes c set used_at = $2
            from ai_apps a
            where c.hash = $1 and c.used_at is null and c.expires_at > $2 and a.id = c.issued_by and a.active and 'apps.install' = any (a.scopes)
            returning c.origin, c.request, c.issued_by
            """, codeHash, now))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            if (await r.ReadAsync(ct))
            {
                var ok = string.Equals(r.GetString(0), origin, StringComparison.OrdinalIgnoreCase);
                return ok ? (InstallRedeem.Ok, r.GetString(1), null, r.GetGuid(2)) : (InstallRedeem.Invalid, null, null, null);
            }
        await using var find = db.Cmd("select origin, link_id from app_install_codes where hash = $1 and used_at is not null and link_id is not null", codeHash);
        await using var fr = await find.ExecuteReaderAsync(ct);
        if (await fr.ReadAsync(ct) && string.Equals(fr.GetString(0), origin, StringComparison.OrdinalIgnoreCase)) return (InstallRedeem.Reused, null, fr.GetGuid(1), null);
        return (InstallRedeem.Invalid, null, null, null);
    }

    /// <summary>Removes the unused codes of an issuing app (it was blocked, lost the scope or was unlinked).</summary>
    public async Task DeleteUnusedAsync(Guid issuedBy, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("delete from app_install_codes where issued_by = $1 and used_at is null", issuedBy);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    public async Task SetLinkAsync(string codeHash, Guid linkId, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update app_install_codes set link_id = $2 where hash = $1", codeHash, linkId);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
