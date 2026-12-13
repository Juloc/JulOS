using System.Data;
using System.IO.Compression;
using System.Text;
using System.Text.RegularExpressions;
using Base.Data;
using Npgsql;

namespace JulOS.Backup;

/// <summary>A failure of the dump or the restore with a stable code (<c>backup.err.&lt;code&gt;</c> has its text); the message is for the console and the owner.</summary>
public sealed class BackupException(string code, string message) : Exception(message)
{
    public string Code { get; } = code;
}

/// <summary>What a dump or a restore touched: the rows of each table, and the ids of the migrations the dump knew.</summary>
public sealed record DumpSummary(IReadOnlyDictionary<string, long> Rows, IReadOnlyList<string> Migrations)
{
    public long TotalRows => Rows.Values.Sum();
}

/// <summary>
/// A logical dump of the database as text, without <c>pg_dump</c> (the image has no client that fits the server's version). It is made of <c>COPY ... FROM stdin</c> blocks, one for each table of the current schema (the tables of the base and of JulOS, everything but the list of migrations), parents
/// before children so the foreign keys hold, read from ONE snapshot (repeatable read, read only: the running server is not disturbed). The schema itself is not in it: the <see cref="Migrator"/> builds it, and the header names the migrations the dump knew (<c>set/NNN_name</c>).
/// A restore builds the schema as the dump had it (<see cref="Migrator.RunUpToAsync"/>), copies the rows in, and only then runs the migrations the dump did not know (<see cref="Migrator.RunRemainingAsync"/>), so the data steps of newer scripts also run on the restored rows (base decision 606).
/// A dump of a newer version is refused. A restore is all or nothing: ONE transaction, taken back at any error, also for a cut-off or damaged file. The format is the new JulOS's own (the magic line says 2): ported from the old
/// JulOS's <c>DbDump</c> without its conversions of older hosts.
/// </summary>
public static partial class DbDump
{
    public const string Magic = "-- JulOS backup format 2";
    private const string EndMarker = "-- end";
    private const string MigrationsLine = "-- migrations ";

    public static async Task<DumpSummary> WriteAsync(NpgsqlDataSource db, TextWriter output, DateTimeOffset now, string migrationTable = Migrator.DefaultTable, CancellationToken ct = default)
    {
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);   // one snapshot for all tables
        await using (var ro = conn.Cmd(tx, "set transaction read only")) await ro.ExecuteNonQueryAsync(ct);

        var migrations = await ReadColumnAsync(conn, tx, $"select id from {migrationTable} order by id", ct);
        var tables = await TablesInOrderAsync(conn, tx, migrationTable, ct);
        await output.WriteLineAsync(Magic);
        await output.WriteLineAsync($"-- created {now.UtcDateTime:yyyy-MM-ddTHH:mm:ssZ}");
        await output.WriteLineAsync(MigrationsLine + string.Join(',', migrations));

        var rows = new Dictionary<string, long>();
        foreach (var table in tables)
        {
            var columns = await ColumnsAsync(conn, tx, table, ct);
            await output.WriteLineAsync($"COPY {table} ({string.Join(", ", columns)}) FROM stdin;");
            long n = 0;
            using (var export = await conn.BeginTextExportAsync($"copy {table} ({string.Join(", ", columns)}) to stdout", ct))
                while (await export.ReadLineAsync(ct) is { } line) { await output.WriteLineAsync(line); n++; }
            await output.WriteLineAsync("\\.");
            rows[table] = n;
        }
        await output.WriteLineAsync(EndMarker);
        await output.FlushAsync(ct);
        return new DumpSummary(rows, migrations);
    }

    /// <summary>Called inside the restore's transaction after the last row and the counters, before the commit: it may throw to take everything back (a sealed value that does not open with the key that is to apply, a key file that cannot be written).</summary>
    public delegate Task BeforeCommit(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct);

    /// <summary>
    /// Reads a dump into the database. A dump that names a migration this server does not know is refused (<c>newer_version</c>). When something is in the database already it stops, unless <paramref name="replace"/>: then everything is replaced.
    /// Inside ONE transaction the schema of the target is dropped and built again only up to the dump's migrations, the rows are copied in, and the migrations the dump did not know run on them (their data steps see the restored rows).
    /// All or nothing: any error (also a cut-off file) leaves the database as it was, schema included. <paramref name="beforeCommit"/> runs after the last row and the counters, still inside the transaction.
    /// </summary>
    public static async Task<DumpSummary> RestoreAsync(NpgsqlDataSource db, TextReader input, bool replace, IEnumerable<MigrationSet> sets, string migrationTable = Migrator.DefaultTable, BeforeCommit? beforeCommit = null, CancellationToken ct = default)
    {
        try { return await RestoreCoreAsync(db, input, replace, sets, migrationTable, beforeCommit, ct); }
        catch (Exception e) when (e is InvalidDataException or EndOfStreamException) { throw new BackupException("cut_off", "The dump is cut off or damaged (the packed file does not end right)."); }
    }

    private static async Task<DumpSummary> RestoreCoreAsync(NpgsqlDataSource db, TextReader input, bool replace, IEnumerable<MigrationSet> sets, string migrationTable, BeforeCommit? beforeCommit, CancellationToken ct)
    {
        if (await input.ReadLineAsync(ct) != Magic) throw new BackupException("not_a_dump", "This is not a dump of the new JulOS (the first line is not right).");
        string[]? dumpMigrations = null;
        string? next;
        while ((next = await input.ReadLineAsync(ct)) is not null && !next.StartsWith("COPY ", StringComparison.Ordinal) && next != EndMarker)
            if (next.StartsWith(MigrationsLine, StringComparison.Ordinal)) dumpMigrations = next[MigrationsLine.Length..].Split(',', StringSplitOptions.RemoveEmptyEntries);
        if (dumpMigrations is null) throw new BackupException("not_a_dump", "The dump does not name its migrations (damaged?).");

        // this version's checksums stand in for the dump's: its header names the ids only, and an applied script is never edited (DATA-02)
        var scripts = sets.SelectMany(s => s.Scripts).ToDictionary(m => m.Id, m => m.Checksum, StringComparer.Ordinal);
        var unknown = dumpMigrations.Where(id => !scripts.ContainsKey(id)).ToList();
        if (unknown.Count > 0) throw new BackupException("newer_version", $"The dump comes from a newer version of JulOS (it knows {unknown[0]}). Update JulOS first.");
        var migrator = new Migrator(db, sets, migrationTable);

        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        var existing = await TablesInOrderAsync(conn, tx, migrationTable, ct);
        if (!replace)
            foreach (var t in existing)
                await using (var any = conn.Cmd(tx, $"select exists (select 1 from {t})"))
                    if ((bool)(await any.ExecuteScalarAsync(ct))!) throw new BackupException("not_empty", $"The database is not empty (table {t}). Only with --force is everything replaced.");
        // The target may be newer than the dump (a started server has migrated it): the schema goes and is built again as the dump had it (base decision 606). Inside this transaction, so an error brings the old schema back.
        bool hasList;
        await using (var probe = conn.Cmd(tx, "select to_regclass($1) is not null", migrationTable)) hasList = (bool)(await probe.ExecuteScalarAsync(ct))!;
        if (existing.Count > 0 || hasList)
        {
            string schema;
            await using (var cur = conn.Cmd(tx, "select quote_ident(current_schema())")) schema = (string)(await cur.ExecuteScalarAsync(ct))!;
            await using (var drop = conn.Cmd(tx, $"drop schema {schema} cascade")) await drop.ExecuteNonQueryAsync(ct);
            await using (var make = conn.Cmd(tx, $"create schema {schema}")) await make.ExecuteNonQueryAsync(ct);
        }
        try { await migrator.RunUpToAsync(conn, tx, dumpMigrations.ToDictionary(id => id, id => scripts[id], StringComparer.Ordinal), ct); }
        catch (InvalidOperationException e) { throw new BackupException("bad_dump", e.Message); }
        var tables = await TablesInOrderAsync(conn, tx, migrationTable, ct);

        var columnsOf = new Dictionary<string, HashSet<string>>();
        foreach (var t in tables) columnsOf[t] = (await ColumnsAsync(conn, tx, t, ct)).ToHashSet();
        var rows = new Dictionary<string, long>();
        var ended = false;
        // "next" is the first line after the head (a COPY or the end)
        for (; next is not null; next = await input.ReadLineAsync(ct))
        {
            if (next == EndMarker) { ended = true; break; }
            if (next.Length == 0) continue;
            var m = CopyHeader().Match(next);
            // table and column names come from a file: only names that exist in the database go into the statement
            if (!m.Success || !columnsOf.TryGetValue(m.Groups[1].Value, out var allowed)) throw new BackupException("bad_dump", "An unexpected line in the dump: " + Shorten(next));
            var cols = m.Groups[2].Value.Split(", ");
            if (cols.Any(c => !allowed.Contains(c))) throw new BackupException("newer_version", $"The dump has columns that {m.Groups[1].Value} does not have (a newer version?).");
            long n = 0;
            using (var import = await conn.BeginTextImportAsync($"copy {m.Groups[1].Value} ({m.Groups[2].Value}) from stdin", ct))
            {
                string? line;
                while ((line = await input.ReadLineAsync(ct)) is not null && line != "\\.") { await import.WriteLineAsync(line); n++; }
                if (line is null) throw new BackupException("cut_off", "The dump is cut off (the file is not complete).");
            }
            rows[m.Groups[1].Value] = n;
        }
        if (!ended) throw new BackupException("cut_off", "The dump is cut off (its end is missing).");

        await SetCountersAsync(conn, tx, ct);
        // the migrations the dump did not know: their data steps run on the restored rows (base decision 606)
        try { await migrator.RunRemainingAsync(conn, tx, ct); }
        catch (InvalidOperationException e) { throw new BackupException("bad_dump", e.Message); }
        await SetCountersAsync(conn, tx, ct);
        var left = (await TablesInOrderAsync(conn, tx, migrationTable, ct)).ToHashSet();
        foreach (var gone in rows.Keys.Where(t => !left.Contains(t)).ToList()) rows.Remove(gone);          // a table that a newer script dropped is not counted
        if (beforeCommit is not null) await beforeCommit(conn, tx, ct);              // an exception here takes everything back: the transaction ends without a commit
        await tx.CommitAsync(ct);
        return new DumpSummary(rows, dumpMigrations);
    }

    /// <summary>COPY writes the ids but does not touch the counters (bigserial, identity, a sequence of a default): without this the next new row fails with "duplicate key". Each counter goes to the largest value of its column, an empty table gets the first value again. The names come from the catalogue and are quoted.</summary>
    private static async Task SetCountersAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var seq = conn.Cmd(tx, """
            do $$
            declare r record; m bigint;
            begin
              for r in
                select quote_ident(c.relname) as t, quote_ident(a.attname) as col,
                       coalesce(pg_get_serial_sequence(quote_ident(c.relname), a.attname),
                                (select (regexp_match(pg_get_expr(d.adbin, d.adrelid), 'nextval\(''(.+)''::regclass\)'))[1] from pg_attrdef d where d.adrelid = c.oid and d.adnum = a.attnum)) as s
                from pg_class c join pg_attribute a on a.attrelid = c.oid and a.attnum > 0 and not a.attisdropped
                where c.relnamespace = current_schema()::regnamespace and c.relkind = 'r'
              loop
                if r.s is null then continue; end if;
                execute format('select max(%s) from %s', r.col, r.t) into m;
                perform setval(r.s::regclass, coalesce(m, 1), m is not null);
              end loop;
            end $$;
            """);
        await seq.ExecuteNonQueryAsync(ct);
    }

    private static string Shorten(string s) => s.Length <= 60 ? s : s[..60] + "…";

    private static async Task<List<string>> ReadColumnAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, string sql, CancellationToken ct)
    {
        var list = new List<string>();
        await using var cmd = conn.Cmd(tx, sql);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(r.GetString(0));
        return list;
    }

    /// <summary>All tables of the current schema (but the list of migrations), parents before children so the foreign keys hold while reading.</summary>
    private static async Task<List<string>> TablesInOrderAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string migrationTable, CancellationToken ct)
    {
        var all = await ReadColumnAsync(conn, tx,
            $"select quote_ident(relname) from pg_class where relnamespace = current_schema()::regnamespace and relkind = 'r' and relname <> '{migrationTable}' order by relname", ct);
        var parents = all.ToDictionary(t => t, _ => new HashSet<string>());
        await using (var cmd = conn.Cmd(tx,
            "select quote_ident(c.relname), quote_ident(p.relname) from pg_constraint k join pg_class c on c.oid = k.conrelid join pg_class p on p.oid = k.confrelid "
            + "where k.contype = 'f' and c.relnamespace = current_schema()::regnamespace and c.oid <> p.oid"))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) if (parents.TryGetValue(r.GetString(0), out var set)) set.Add(r.GetString(1));
        var ordered = new List<string>();
        while (ordered.Count < all.Count)
        {
            var ready = all.Where(t => !ordered.Contains(t) && parents[t].All(ordered.Contains)).ToList();
            if (ready.Count == 0) throw new BackupException("bad_dump", "The foreign keys make a circle; no order can be found.");
            ordered.AddRange(ready);
        }
        return ordered;
    }

    private static async Task<List<string>> ColumnsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string table, CancellationToken ct)
    {
        await using var cmd = conn.Cmd(tx, "select quote_ident(attname) from pg_attribute where attrelid = $1::regclass and attnum > 0 and not attisdropped and attgenerated = '' order by attnum", table);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<string>();
        while (await r.ReadAsync(ct)) list.Add(r.GetString(0));
        return list;
    }

    [GeneratedRegex(@"^COPY (\S+) \((.+)\) FROM stdin;$")]
    private static partial Regex CopyHeader();

    /// <summary>Opens a dump to read: gzip, or text that is unpacked already.</summary>
    public static StreamReader OpenForReading(string path)
    {
        var fs = File.OpenRead(path);
        var b1 = fs.ReadByte();
        var b2 = fs.ReadByte();
        fs.Position = 0;
        Stream s = b1 == 0x1f && b2 == 0x8b ? new GZipStream(fs, CompressionMode.Decompress) : fs;
        return new StreamReader(s, new UTF8Encoding(false));
    }
}
