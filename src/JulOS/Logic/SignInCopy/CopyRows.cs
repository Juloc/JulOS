using System.Data;
using System.Security.Cryptography;
using System.Text;
using Npgsql;

namespace JulOS.SignInCopy;

/// <summary>One column of a table as the copy sees it: the name, the type and whether it may be null (what both sides must agree on).</summary>
internal sealed record CopyColumn(string Name, string Type, bool Nullable, bool Identity, string? Sequence);

/// <summary>
/// The rows of the copy (docs/SIGNIN-SERVICE.md, step 2): reads a table of one transaction, writes it into another, and makes the SHA-256 of its rows. A row travels as JSON (<c>to_jsonb</c> out, <c>jsonb_populate_recordset</c> in), so every type
/// of the tables (uuid, text[], jsonb, bytea, timestamptz) arrives exactly as it was and a sealed value stays the bytes it is: nothing is opened, nothing is written again. The hash is of the rows in the order of their own text (a binary collation, so
/// the two databases cannot disagree on the order), made on the SOURCE while it is read and on the TARGET by reading it again inside the write transaction. The hash is SHA-256 of .NET (CODE-03). Logic: it takes the transactions, it never opens one.
/// </summary>
internal static class CopyRows
{
    public const int Batch = 200;

    private static string Q(string identifier) => "\"" + identifier.Replace("\"", "\"\"") + "\"";

    /// <summary>The columns of a table that the copy writes (not the generated ones), in the order of the table; null when the table is not there.</summary>
    public static async Task<List<CopyColumn>?> ColumnsAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string table, CancellationToken ct)
    {
        var list = new List<CopyColumn>();
        await using (var cmd = new NpgsqlCommand(
            "select column_name, udt_name, is_nullable = 'YES', is_identity = 'YES', column_default from information_schema.columns where table_schema = current_schema() and table_name = $1 and is_generated = 'NEVER' order by ordinal_position", conn, tx)
            { Parameters = { new() { Value = table } } })
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                list.Add(new CopyColumn(r.GetString(0), r.GetString(1), r.GetBoolean(2), r.GetBoolean(3), r.IsDBNull(4) || !r.GetString(4).StartsWith("nextval(", StringComparison.Ordinal) ? null : "serial"));
        if (list.Count == 0) return null;
        for (var i = 0; i < list.Count; i++)
        {
            if (!list[i].Identity && list[i].Sequence is null) continue;
            await using var seq = new NpgsqlCommand("select pg_get_serial_sequence($1, $2)", conn, tx) { Parameters = { new() { Value = Q(table) }, new() { Value = list[i].Name } } };
            list[i] = list[i] with { Sequence = await seq.ExecuteScalarAsync(ct) as string };
        }
        return list;
    }

    /// <summary>The columns of the primary key, in order.</summary>
    public static async Task<List<string>> KeyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, string table, CancellationToken ct)
    {
        var list = new List<string>();
        await using var cmd = new NpgsqlCommand(
            "select a.attname from pg_index i join pg_attribute a on a.attrelid = i.indrelid and a.attnum = any (i.indkey) where i.indrelid = ($1)::regclass and i.indisprimary order by array_position(i.indkey::int2[], a.attnum)", conn, tx)
            { Parameters = { new() { Value = Q(table) } } };
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) list.Add(r.GetString(0));
        return list;
    }

    private static string Select(CopyTable table, IReadOnlyList<CopyColumn> columns) =>
        $"select j from (select to_jsonb(t)::text as j from (select {string.Join(", ", columns.Select(c => Q(c.Name)))} from {Q(table.Name)}{(table.Where is null ? "" : " where " + table.Where)}) t) x order by j collate \"C\"";

    /// <summary>Reads the rows of a table in the fixed order: each one as the text of its JSON.</summary>
    public static async IAsyncEnumerable<string> ReadAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CopyTable table, IReadOnlyList<CopyColumn> columns, [System.Runtime.CompilerServices.EnumeratorCancellation] CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand(Select(table, columns), conn, tx);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        while (await r.ReadAsync(ct)) yield return r.GetString(0);
    }

    /// <summary>The number of rows and the SHA-256 of them (each row's text and a line feed, in the fixed order), as lower-case hex.</summary>
    public static async Task<(long Rows, string Hash)> HashAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CopyTable table, IReadOnlyList<CopyColumn> columns, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long rows = 0;
        await foreach (var row in ReadAsync(conn, tx, table, columns, ct)) { hash.AppendData(Encoding.UTF8.GetBytes(row)); hash.AppendData("\n"u8); rows++; }
        return (rows, Convert.ToHexStringLower(hash.GetHashAndReset()));
    }

    /// <summary>The key of a row (the text of its JSON): the raw values of the key columns, in the order of the key.</summary>
    public static string KeyOf(string row, IReadOnlyList<string> key)
    {
        using var doc = System.Text.Json.JsonDocument.Parse(row);
        return string.Join('\u001f', key.Select(k => doc.RootElement.GetProperty(k).GetRawText()));
    }

    /// <summary>
    /// The count and hash of the rows of the target whose key the source has (the way back keeps the rows only the target has), in the same fixed order, and how many rows it has that the source has not.
    /// </summary>
    public static async Task<(long Rows, string Hash, long Others)> HashAmongAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CopyTable table, IReadOnlyList<CopyColumn> columns, IReadOnlyList<string> key, HashSet<string> wanted, CancellationToken ct)
    {
        using var hash = IncrementalHash.CreateHash(HashAlgorithmName.SHA256);
        long rows = 0, others = 0;
        await foreach (var row in ReadAsync(conn, tx, table, columns, ct))
        {
            if (!wanted.Contains(KeyOf(row, key))) { others++; continue; }
            hash.AppendData(Encoding.UTF8.GetBytes(row)); hash.AppendData("\n"u8); rows++;
        }
        return (rows, Convert.ToHexStringLower(hash.GetHashAndReset()), others);
    }

    /// <summary>Takes away the rows the copy owns (the rows of the condition when there is one).</summary>
    public static async Task DeleteAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CopyTable table, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand($"delete from {Q(table.Name)}{(table.Where is null ? "" : " where " + table.Where)}", conn, tx);
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>Writes a batch of rows (the texts of their JSON). <paramref name="key"/> not null: a row that is there (same key) is written over, one that is not is added; null: plain insert.</summary>
    public static async Task WriteAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CopyTable table, IReadOnlyList<CopyColumn> columns, IReadOnlyList<string>? key, List<string> rows, CancellationToken ct)
    {
        if (rows.Count == 0) return;
        var names = string.Join(", ", columns.Select(c => Q(c.Name)));
        var upsert = "";
        if (key is { Count: > 0 })
        {
            var rest = columns.Where(c => !key.Contains(c.Name)).Select(c => $"{Q(c.Name)} = excluded.{Q(c.Name)}").ToList();
            upsert = $" on conflict ({string.Join(", ", key.Select(Q))}) " + (rest.Count == 0 ? "do nothing" : "do update set " + string.Join(", ", rest));
        }
        var identity = columns.Any(c => c.Identity) ? " overriding system value" : "";
        await using var cmd = new NpgsqlCommand($"insert into {Q(table.Name)} ({names}){identity} select {names} from jsonb_populate_recordset(null::{Q(table.Name)}, $1::jsonb){upsert}", conn, tx)
            { Parameters = { new() { Value = "[" + string.Join(",", rows) + "]", NpgsqlDbType = NpgsqlTypes.NpgsqlDbType.Text } } };
        await cmd.ExecuteNonQueryAsync(ct);
        rows.Clear();
    }

    /// <summary>Puts a sequence behind the largest value the copy wrote, so the next row of the target gets a free number.</summary>
    public static async Task FixSequenceAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CopyTable table, CopyColumn column, CancellationToken ct)
    {
        if (column.Sequence is null) return;
        await using var cmd = new NpgsqlCommand($"select setval($1::regclass, coalesce((select max({Q(column.Name)}) from {Q(table.Name)}), 1), (select max({Q(column.Name)}) from {Q(table.Name)}) is not null)", conn, tx)
            { Parameters = { new() { Value = column.Sequence } } };
        await cmd.ExecuteNonQueryAsync(ct);
    }

    /// <summary>The same table has the same columns on both sides (name, type, null): otherwise the two databases do not hold the same scripts and nothing is copied.</summary>
    public static bool Same(IReadOnlyList<CopyColumn> a, IReadOnlyList<CopyColumn> b) =>
        a.Count == b.Count && a.Zip(b).All(p => p.First.Name == p.Second.Name && p.First.Type == p.Second.Type && p.First.Nullable == p.Second.Nullable);

    /// <summary>
    /// Which tables this connection really reads: the system identifier of the server (<c>pg_control_system()</c>), the oid of the database and the schema in use. Two connection strings that name the same tables (<c>localhost</c> and <c>127.0.0.1</c>, a
    /// name and its address, a port that is forwarded) give the same text, which the strings never show. A failed look is not caught: a copy that cannot tell is refused.
    /// </summary>
    public static async Task<string> IdentityAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("select (select system_identifier from pg_control_system())::text || ':' || (select oid from pg_database where datname = current_database())::text || ':' || coalesce(current_schema(), '')", conn, tx);
        return (string)(await cmd.ExecuteScalarAsync(ct) ?? throw new InvalidOperationException("identity"));
    }

    /// <summary>Whether the schema in use holds a table that only JulOS has (<see cref="CopyPlan.JulosOnly"/>): then it is JulOS or a copy of it, never the sign-in service.</summary>
    public static async Task<bool> HoldsJulosTablesAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("select exists (select 1 from information_schema.tables where table_schema = current_schema() and table_name = any ($1))", conn, tx)
            { Parameters = { new() { Value = CopyPlan.JulosOnly } } };
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    /// <summary>The people who come in only through an outside provider (<c>users.outside</c>: a hub or provider subject and no password here) and the connections to a provider (<c>outside_accounts</c>, when the table is there).</summary>
    public static async Task<(long People, long Connections)> OutsideAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var people = new NpgsqlCommand("select count(*) from users where outside", conn, tx);
        var p = (long)(await people.ExecuteScalarAsync(ct) ?? 0L);
        await using var there = new NpgsqlCommand("select to_regclass('outside_accounts') is not null", conn, tx);
        if (await there.ExecuteScalarAsync(ct) is not true) return (p, 0);
        await using var accounts = new NpgsqlCommand("select count(*) from outside_accounts", conn, tx);
        return (p, (long)(await accounts.ExecuteScalarAsync(ct) ?? 0L));
    }

    /// <summary>Whether the database holds a person.</summary>
    public static async Task<bool> HasPeopleAsync(NpgsqlConnection conn, NpgsqlTransaction tx, CancellationToken ct)
    {
        await using var cmd = new NpgsqlCommand("select exists (select 1 from users)", conn, tx);
        return await cmd.ExecuteScalarAsync(ct) is true;
    }

    /// <summary>The transaction of the source: repeatable read and read only, in UTC (the text of a time must not depend on a session).</summary>
    public static async Task<NpgsqlTransaction> BeginReadAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var tx = await conn.BeginTransactionAsync(IsolationLevel.RepeatableRead, ct);
        await using (var ro = new NpgsqlCommand("set transaction read only", conn, tx)) await ro.ExecuteNonQueryAsync(ct);
        await using (var zone = new NpgsqlCommand("set local time zone 'UTC'", conn, tx)) await zone.ExecuteNonQueryAsync(ct);
        return tx;
    }

    /// <summary>The transaction of the target: one write transaction, in UTC.</summary>
    public static async Task<NpgsqlTransaction> BeginWriteAsync(NpgsqlConnection conn, CancellationToken ct)
    {
        var tx = await conn.BeginTransactionAsync(IsolationLevel.ReadCommitted, ct);
        await using var zone = new NpgsqlCommand("set local time zone 'UTC'", conn, tx);
        await zone.ExecuteNonQueryAsync(ct);
        return tx;
    }
}
