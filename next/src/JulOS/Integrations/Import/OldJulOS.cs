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
    public static Task<OldAccounts> ReadAsync(string stagingConnection, string targetConnection, CancellationToken ct = default) =>
        InSnapshotAsync(stagingConnection, targetConnection, (conn, tx) => ReadAccountsAsync(conn, tx, ct), ct);

    /// <summary>
    /// Opens the staging database for ONE read-only snapshot, after the same refusals for every command that reads it: the same database as the target, a database that cannot be opened, one that another connection is open to (a live one).
    /// </summary>
    private static async Task<T> InSnapshotAsync<T>(string stagingConnection, string targetConnection, Func<NpgsqlConnection, NpgsqlTransaction, Task<T>> read, CancellationToken ct)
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

        return await read(conn, tx);
    }

    private static async Task<OldAccounts> ReadAccountsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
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
        return new OldAccounts(people, codes, passkeys, history, pinned, await ReadIssuerAsync(conn, tx, ct), await ReadLinksAsync(conn, tx, ct), await ReadHostsAsync(conn, tx, ct), await ReadSettingsAsync(conn, tx, ct));
    }

    /// <summary>
    /// The saved connections (step 6, the Remote app's vault): every row of <c>connections</c> as stored, and the login of every host (<c>hosts.login_*</c>, old migration 020). Same safety as every read of the old copy (never a live database, read only). A copy that lacks
    /// a table or one of the columns says which one, so nothing is half read.
    /// </summary>
    public static Task<OldConnections> ReadConnectionsAsync(string stagingConnection, string targetConnection, CancellationToken ct = default) =>
        InSnapshotAsync(stagingConnection, targetConnection, async (conn, tx) =>
        {
            async Task Need(string table, params string[] columns)
            {
                if (await Scalar(conn, tx, "select to_regclass($1) is not null", ct, "public." + table) is not true)
                    throw new ImportException($"The staging database has no table '{table}': it is not a restored backup of the old JulOS.");
                foreach (var c in columns)
                    if (await Scalar(conn, tx, "select exists (select 1 from information_schema.columns where table_schema = 'public' and table_name = $1 and column_name = $2)", ct, table, c) is not true)
                        throw new ImportException($"The staging database has no {table}.{c}: start the old JulOS of a recent version once on it, or restore a newer backup.");
            }
            await Need("users");
            await Need("hosts", "login_user", "login_secret", "login_targets");
            await Need("connections", "host_id", "secret", "host_key", "cert_fingerprint", "drive_share", "drive_write", "domain", "notes", "keyboard_layout", "program", "workdir", "keep_alive", "custom_command", "own_login", "resolution", "performance");
            var logins = await Rows(conn, tx, "select id, user_id, login_user, login_secret, login_targets from hosts order by id",
                r => new OldHostLogin(r.GetGuid(0), r.GetGuid(1), r.TextOrNull(2), r.IsDBNull(3) ? null : (byte[])r[3], r.IsDBNull(4) ? [] : r.GetFieldValue<string[]>(4)), ct);
            var rows = await Rows(conn, tx,
                "select id, user_id, name, kind, host, port, username, secret, host_id, host_key, cert_fingerprint, drive_share, drive_write, domain, notes, keyboard_layout, program, workdir, keep_alive, custom_command, own_login, resolution, performance from connections order by user_id, sort, created_at, id",
                r => new OldConnection(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.GetString(4), r.GetInt32(5), r.GetString(6), r.IsDBNull(7) ? null : (byte[])r[7], r.IsDBNull(8) ? null : r.GetGuid(8), r.TextOrNull(9), r.TextOrNull(10),
                    r.GetBoolean(11), r.GetBoolean(12), r.GetString(13), r.GetString(14), r.GetString(15), r.GetString(16), r.GetString(17), r.GetBoolean(18), r.GetString(19), r.GetBoolean(20), r.GetString(21), r.GetBoolean(22)), ct);
            return new OldConnections(rows, logins);
        }, ct);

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

    /// <summary>
    /// The app links (step 4, S5): <c>app_links</c> with the rights of the <c>ai_apps</c> key they point at. A copy from before migration 035 has none and gives nothing; the generation (046) and the entry at the AI app (037) are read when the columns are there. The hash of the key is
    /// NOT read: it could not be written in the base's form (see <see cref="AccountPlanner"/>), so it has no use here.
    /// </summary>
    private static async Task<OldLinks> ReadLinksAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        if (await Scalar(conn, tx, "select to_regclass('public.app_links') is not null and to_regclass('public.ai_apps') is not null", ct) is not true) return OldLinks.Empty;
        async Task<bool> Has(string column) => await Scalar(conn, tx, "select exists (select 1 from information_schema.columns where table_schema = 'public' and table_name = 'app_links' and column_name = $1)", ct, column) is true;
        var generation = await Has("generation") ? "l.generation" : "1::bigint";
        var remote = await Has("ai_remote_id") ? "l.ai_remote_id" : "null::uuid";
        var links = await Rows(conn, tx,
            $"select l.id, l.origin, l.name, l.oidc_app_id, l.return_uri, l.linked_at, l.revoked_at, {generation}, {remote}, coalesce(a.scopes, '{{}}'::text[]) from app_links l left join ai_apps a on a.id = l.ai_app_id order by l.linked_at, l.id",
            r => new OldLink(r.GetGuid(0), r.GetString(1), r.GetString(2), r.IsDBNull(3) ? null : r.GetGuid(3), r.GetString(4), r.Time(5), r.IsDBNull(6) ? null : r.Time(6), r.GetInt64(7), r.IsDBNull(8) ? null : r.GetGuid(8), r.GetFieldValue<string[]>(9)), ct);
        var unlinked = (long)(await Scalar(conn, tx, "select count(*) from ai_apps where id not in (select ai_app_id from app_links where ai_app_id is not null)", ct))!;
        var choices = await Scalar(conn, tx, "select to_regclass('public.app_notify_choice') is not null", ct) is true ? (long)(await Scalar(conn, tx, "select count(*) from app_notify_choice", ct))! : 0;
        return new OldLinks(links, (int)unlinked, (int)choices);
    }

    /// <summary>
    /// The machines (step 6a): <c>hosts</c> and <c>agents</c> as the old migrations 008 to 017 made them, from the same snapshot. The hash of the token is read as stored; the open codes and the saved connections are only counted. A copy from before migration 008 has no table and gives nothing.
    /// </summary>
    private static async Task<OldHosts> ReadHostsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        if (await Scalar(conn, tx, "select to_regclass('public.hosts') is not null and to_regclass('public.agents') is not null and exists (select 1 from information_schema.columns where table_schema = 'public' and table_name = 'agents' and column_name = 'host_id')", ct) is not true) return OldHosts.Empty;
        async Task<bool> Has(string column) => await Scalar(conn, tx, "select exists (select 1 from information_schema.columns where table_schema = 'public' and table_name = 'agents' and column_name = $1)", ct, column) is true;
        var autoUpdate = await Has("auto_update") ? "auto_update" : "false";
        var control = await Has("control") ? "control" : "'read'";
        var hosts = await Rows(conn, tx, "select id, user_id, name, created_at from hosts order by created_at, id", r => new OldHost(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.Time(3)), ct);
        var agents = await Rows(conn, tx, $"select host_id, user_id, token_hash, created_at, last_seen, version, platform, hostname, os, {autoUpdate}, {control} from agents order by created_at, host_id",
            r => new OldAgent(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.Time(3), r.IsDBNull(4) ? null : r.Time(4), r.TextOrNull(5), r.TextOrNull(6), r.TextOrNull(7), r.TextOrNull(8), r.GetBoolean(9), r.GetString(10)), ct);
        var codes = (long)(await Scalar(conn, tx, "select count(*) from agent_codes", ct))!;
        var connections = await Scalar(conn, tx, "select to_regclass('public.connections') is not null", ct) is true ? (long)(await Scalar(conn, tx, "select count(*) from connections", ct))! : 0;
        return new OldHosts(hosts, agents, (int)codes, (int)connections);
    }

    /// <summary>
    /// The settings (step 9b): every row of <c>instance_settings</c> and of <c>user_settings</c> as stored, and the number of rows of <c>user_wallpaper</c> (the pictures are not read: nothing in the base takes them). A copy without one of the tables gives nothing for it.
    /// </summary>
    private static async Task<OldSettings> ReadSettingsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        async Task<bool> Has(string table) => await Scalar(conn, tx, "select to_regclass($1) is not null", ct, "public." + table) is true;
        var instance = await Rows(conn, tx, "select key, value::text from instance_settings order by key", r => new OldInstanceSetting(r.GetString(0), r.GetString(1)), ct);
        var person = await Has("user_settings")
            ? await Rows(conn, tx, "select user_id, key, value::text from user_settings order by user_id, key", r => new OldPersonSetting(r.GetGuid(0), r.GetString(1), r.GetString(2)), ct)
            : [];
        var wallpapers = await Has("user_wallpaper") ? (long)(await Scalar(conn, tx, "select count(*) from user_wallpaper", ct))! : 0;
        return new OldSettings(instance, person, (int)wallpapers);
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
