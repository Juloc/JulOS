using System.Data;
using Base.Data;
using Npgsql;

namespace JulOS.Import;

/// <summary>
/// The old JulOS as the import sees it: a PostgreSQL database that holds a RESTORED BACKUP, never the live one (docs/ON-BASE.md, "Tables: old to new"). This is the one place that
/// talks to it. It reads, in one read-only snapshot, the tables the accounts part carries, and it refuses a database that looks alive.
/// </summary>
public static class OldJulOS
{
    /// <summary>The last of the old migrations the accounts part needs (passkeys). A database that does not know it is too old to read.</summary>
    public const string NeededMigration = "027_passkeys";

    /// <summary>The instance setting of the old JulOS that names the owner (the person who is administrator in every app).</summary>
    public const string OwnerKey = "oidc.owner";

    /// <summary>The instance setting of the old JulOS that holds the public address of the sign-in centre (the <c>iss</c> of every token); the new JulOS keeps the same key.</summary>
    public const string IssuerAddressKey = "oidc.issuer";

    /// <summary>
    /// Reads the accounts of the restored copy. Refuses (<see cref="ImportException"/>) when another connection is open to that database (a running JulOS keeps some, so a live database is
    /// never read), when it is the same database as the target, when it lacks a table or the migration of passkeys, and the like. Nothing is written to it: the transaction is read-only.
    /// </summary>
    public static async Task<OldAccounts> ReadAsync(string stagingConnection, string targetConnection, CancellationToken ct = default)
    {
        var staging = new NpgsqlConnectionStringBuilder(stagingConnection);
        var target = new NpgsqlConnectionStringBuilder(targetConnection);
        if (SameDatabase(staging, target)) throw new ImportException("The staging database and the new JulOS database are the same one. The import reads a restored copy of the old JulOS and writes into the new one.");

        // no pool: the connection of this read is the only one this process leaves open, and it closes with the read
        staging.Pooling = false;
        staging.GssEncryptionMode = GssEncryptionMode.Disable;
        await using var conn = new NpgsqlConnection(staging.ConnectionString);
        try { await conn.OpenAsync(ct); }
        catch (NpgsqlException e) { throw new ImportException("The staging database cannot be opened: " + e.Message); }

        // a live JulOS keeps connections open all the time; a restored copy that nobody uses has none besides this one
        const string OthersSql = "select count(*) from pg_stat_activity where datname = current_database() and pid <> pg_backend_pid()";
        var others = (long)(await Scalar(conn, null, OthersSql, ct))!;
        // a connection that was closed a moment ago (the restore that made the copy) is gone from the list a moment later: look once more before the import says the copy is in use (a live JulOS never has none)
        if (others > 0) { await Task.Delay(1500, ct); others = (long)(await Scalar(conn, null, OthersSql, ct))!; }
        if (others > 0)
            throw new ImportException($"The staging database is in use: {others} other connection(s) are open to it. The import reads a restored backup that nobody uses, never a live database. Restore the backup into a database of its own and try again.");

        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);        // one snapshot for every table
        await using (var ro = conn.Cmd(tx, "set transaction read only")) await ro.ExecuteNonQueryAsync(ct);

        await RequireAsync(conn, tx, ct);

        var people = await Rows(conn, tx, "select id, name, password_hash, totp_secret, totp_confirmed, totp_last_step, created_at, oidc_sub from users order by created_at, id",
            r => new OldPerson(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetBoolean(4), r.GetInt64(5), r.Time(6), r.GetGuid(7)), ct);
        var codes = await Rows(conn, tx, "select user_id, code_hash from recovery_codes order by user_id, code_hash", r => new OldRecoveryCode(r.GetGuid(0), r.GetString(1)), ct);
        var passkeys = await Rows(conn, tx,
            "select id, user_id, credential_id, public_key, sign_count, name, aaguid, backup_eligible, backed_up, created_at, last_used_at from passkeys order by created_at, id",
            r => new OldPasskey(r.GetGuid(0), r.GetGuid(1), (byte[])r[2], (byte[])r[3], r.GetInt64(4), r.GetString(5), r.IsDBNull(6) ? null : r.GetGuid(6), r.GetBoolean(7), r.GetBoolean(8), r.Time(9), r.IsDBNull(10) ? null : r.Time(10)), ct);
        var history = await Rows(conn, tx, "select id, at, user_name, event, detail from security_audit order by id", r => new OldHistoryLine(r.GetInt64(0), r.Time(1), r.GetString(2), r.GetString(3), r.TextOrNull(4)), ct);

        // the value is a JSON string holding the id of the person (the old code wrote to_jsonb(id::text)); anything else is "never pinned", as it would be for the old server
        var owner = await Scalar(conn, tx, "select value #>> '{}' from instance_settings where key = $1", ct, OwnerKey);
        Guid? pinned = owner is string text && Guid.TryParse(text, out var id) ? id : null;
        return new OldAccounts(people, codes, passkeys, history, pinned, await ReadIssuerAsync(conn, tx, ct));
    }

    /// <summary>The sign-in centre: apps, roles, keys and the address, from the same snapshot. The tables are there from the old migration 024; the backchannel flag from 025 (a copy that lacks a column says so in <see cref="RequireAsync"/>).</summary>
    private static async Task<OldIssuer> ReadIssuerAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        var apps = await Rows(conn, tx,
            "select id, name, client_id, secret_hash, redirect_uris, post_logout_uris, backchannel_uri, roles, enabled, created_at, secret_changed_at, backchannel_private from oidc_apps order by created_at, id",
            r => new OldIssuerApp(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetFieldValue<string[]>(4), r.GetFieldValue<string[]>(5), r.TextOrNull(6), r.GetFieldValue<string[]>(7), r.GetBoolean(8), r.Time(9), r.Time(10), r.GetBoolean(11)), ct);
        var roles = await Rows(conn, tx, "select app_id, user_id, role from oidc_roles order by app_id, user_id", r => new OldIssuerRole(r.GetGuid(0), r.GetGuid(1), r.GetString(2)), ct);
        var keys = await Rows(conn, tx, "select id, kid, alg, public_key, private_sealed, created_at, retired_at from oidc_keys order by created_at, id",
            r => new OldIssuerKey(r.GetGuid(0), r.GetString(1), r.GetString(2), (byte[])r[3], r.IsDBNull(4) ? null : (byte[])r[4], r.Time(5), r.IsDBNull(6) ? null : r.Time(6)), ct);
        var address = await Scalar(conn, tx, "select value #>> '{}' from instance_settings where key = $1", ct, IssuerAddressKey);
        return new OldIssuer(apps, roles, keys, address as string);
    }

    private static bool SameDatabase(NpgsqlConnectionStringBuilder a, NpgsqlConnectionStringBuilder b) =>
        string.Equals(a.Host, b.Host, StringComparison.OrdinalIgnoreCase) && a.Port == b.Port && string.Equals(a.Database, b.Database, StringComparison.Ordinal);

    /// <summary>The tables and columns the read needs, and the migration of passkeys: one clear message instead of a failed statement later.</summary>
    private static async Task RequireAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        string[] tables = ["users", "recovery_codes", "passkeys", "security_audit", "instance_settings", "schema_migrations", "oidc_apps", "oidc_roles", "oidc_keys"];
        foreach (var table in tables)
            if (await Scalar(conn, tx, "select to_regclass($1) is not null", ct, "public." + table) is not true)
                throw new ImportException($"The staging database has no table '{table}': it is not a restored backup of the old JulOS (or an old one that does not know it yet).");
        if (await Scalar(conn, tx, "select exists (select 1 from schema_migrations where id = $1)", ct, NeededMigration) is not true)
            throw new ImportException($"The staging database does not know the migration {NeededMigration}. Start the old JulOS of a recent version once on it, or restore a newer backup.");
        if (await Scalar(conn, tx, "select exists (select 1 from information_schema.columns where table_schema = 'public' and table_name = 'users' and column_name = 'oidc_sub')", ct) is not true)
            throw new ImportException("The staging database has no users.oidc_sub (migration 024): the apps could not find their people again.");
        if (await Scalar(conn, tx, "select exists (select 1 from information_schema.columns where table_schema = 'public' and table_name = 'oidc_apps' and column_name = 'backchannel_private')", ct) is not true)
            throw new ImportException("The staging database has no oidc_apps.backchannel_private (migration 025): start the old JulOS of a recent version once on it, or restore a newer backup.");
    }

    private static async Task<object?> Scalar(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, CancellationToken ct, params object?[] args)
    {
        await using var cmd = conn.Cmd(tx, sql, args);
        var value = await cmd.ExecuteScalarAsync(ct);
        return value is DBNull ? null : value;
    }

    private static async Task<List<T>> Rows<T>(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, Func<NpgsqlDataReader, T> map, CancellationToken ct)
    {
        await using var cmd = conn.Cmd(tx, sql);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<T>();
        while (await r.ReadAsync(ct)) list.Add(map(r));
        return list;
    }
}
