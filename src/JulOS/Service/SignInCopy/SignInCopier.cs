using Base.Accounts;
using JulOS.Backup;
using Npgsql;

namespace JulOS.SignInCopy;

/// <summary>
/// The copy of the sign-in tables between JulOS's database and the sign-in service's (docs/SIGNIN-SERVICE.md, step 2, decision 131). ONE read transaction on the source (repeatable read, read only: every table is of the same moment) and ONE write
/// transaction on the target. The steps, in this order, and nothing is kept unless all of them hold:
/// <list type="number">
/// <item>the two ends are not the same database (the system identifier, the oid and the schema the server says, never the strings of the connections), and the end that is the service holds none of the tables that only JulOS has (<c>same_database</c>, <c>target_is_julos</c>, <c>source_is_julos</c>);</item>
/// <item>both databases hold every table of <see cref="CopyPlan"/> with the same columns (otherwise the scripts differ, <c>schema_differs</c>, or the target was never started once, <c>target_not_ready</c>);</item>
/// <item>toward the service: a target that already holds a person is refused (<c>target_has_people</c>) unless <c>replace</c> is given, which first takes away what the copy owns in it;</item>
/// <item>every table is copied row for row (sealed values as the bytes they are), and its rows are counted and hashed on both sides (<see cref="CopyRows"/>);</item>
/// <item>the sequences stand behind the copied numbers; the sealed values of the copied tables are opened with the key of this server (a key that does not fit is a failure: the service would hold values it cannot read);</item>
/// <item>every table has the same count and hash on both sides, else everything is taken back.</item>
/// </list>
/// The direction decides what happens to the rows the target already has. Toward the service the tables the copy owns are emptied and written again (the service's database holds nothing else of the people), and both sides agree row for row. Toward JulOS
/// (<c>--reverse</c>, the way back of step 5, decision 132) NOTHING is deleted: every row of the service is written by its primary key (over the row JulOS has, or added), the instance settings are not written at all (JulOS keeps its own), and the rows that only JulOS has
/// stay; the check then compares the service's rows with the same rows of JulOS, and the number of rows only JulOS has is printed as information.
/// </summary>
public static class SignInCopier
{
    /// <summary>The copy; a failure of the database comes out as a <see cref="CopyFailure"/> (the SQLSTATE and the table, nothing else), and everything the target had is as it was (its transaction is not committed).</summary>
    public static async Task<CopyReport> RunAsync(NpgsqlDataSource source, NpgsqlDataSource target, bool replace, bool reverse, SecretBox box, CancellationToken ct = default)
    {
        var at = "-";
        try { return await CopyAsync(source, target, replace, reverse, box, t => at = t, ct); }
        catch (PostgresException pg) { throw new CopyFailure(pg.SqlState, at); }
    }

    private static async Task<CopyReport> CopyAsync(NpgsqlDataSource source, NpgsqlDataSource target, bool replace, bool reverse, SecretBox box, Action<string> now, CancellationToken ct)
    {
        await using var from = await source.OpenConnectionAsync(ct);
        await using var to = await target.OpenConnectionAsync(ct);
        await using var read = await CopyRows.BeginReadAsync(from, ct);
        await using var write = await CopyRows.BeginWriteAsync(to, ct);

        // 0. two ends that are one database are refused: the copy empties what it writes into and would read nothing (compared by what the server says, not by the strings of the connections);
        //    and the sign-in service's end never holds a table that only JulOS has (the end that is JulOS is the target of the way back, and the source of the way forward)
        if (await CopyRows.IdentityAsync(from, read, ct) == await CopyRows.IdentityAsync(to, write, ct)) return Refused("same_database");
        if (await CopyRows.HoldsJulosTablesAsync(reverse ? from : to, reverse ? read : write, ct)) return Refused(reverse ? "source_is_julos" : "target_is_julos");

        // 1. the tables are there and agree; the way back needs a key for every table (it writes by key), and it has no replace (it never deletes)
        if (reverse && replace) return Refused("replace_not_for_reverse");
        var plan = reverse ? CopyPlan.Back : CopyPlan.Tables;
        var layout = new Dictionary<string, (List<CopyColumn> Columns, List<string> Key)>();
        foreach (var table in plan)
        {
            now(table.Name);
            var mine = await CopyRows.ColumnsAsync(from, read, table.Name, ct);
            var theirs = await CopyRows.ColumnsAsync(to, write, table.Name, ct);
            if (mine is null) return Refused("source_not_ready:" + table.Name);
            if (theirs is null) return Refused("target_not_ready:" + table.Name);
            if (!CopyRows.Same(mine, theirs)) return Refused("schema_differs:" + table.Name);
            var key = await CopyRows.KeyAsync(to, write, table.Name, ct);
            if (reverse && key.Count == 0) return Refused("no_key:" + table.Name);
            layout[table.Name] = (theirs, key);
        }

        // 2. toward the service: a target with people is refused, or replaced on purpose; whatever else the copy owns in it (a signing key or a setting that a start of the service wrote) is taken away too, the children first.
        //    Toward JulOS nothing is taken away: JulOS holds people, and a row of it that the service lacks (a person made since, with a host, a grant, a vault) stays
        if (!reverse)
        {
            if (await CopyRows.HasPeopleAsync(to, write, ct) && !replace) return Refused("target_has_people");
            foreach (var table in plan.Reverse()) { now(table.Name); await CopyRows.DeleteAsync(to, write, table, ct); }
        }

        // 3. the rows, table by table; toward JulOS every row is written by its key (a row that is there is written over, one that is not is added)
        var checks = new List<CopyCheck>();
        foreach (var table in plan)
        {
            now(table.Name);
            var (columns, key) = layout[table.Name];
            var byKey = reverse ? key : null;
            var wanted = new HashSet<string>(StringComparer.Ordinal);
            var batch = new List<string>(CopyRows.Batch);
            await foreach (var row in CopyRows.ReadAsync(from, read, table, columns, ct))
            {
                if (reverse) wanted.Add(CopyRows.KeyOf(row, key));
                batch.Add(row);
                if (batch.Count >= CopyRows.Batch) await CopyRows.WriteAsync(to, write, table, columns, byKey, batch, ct);
            }
            await CopyRows.WriteAsync(to, write, table, columns, byKey, batch, ct);
            foreach (var column in columns.Where(c => c.Sequence is not null)) await CopyRows.FixSequenceAsync(to, write, table, column, ct);
            var mine = await CopyRows.HashAsync(from, read, table, columns, ct);
            if (reverse)
            {
                var theirs = await CopyRows.HashAmongAsync(to, write, table, columns, key, wanted, ct);
                checks.Add(new CopyCheck(table.Name, mine.Rows, mine.Hash, theirs.Rows, theirs.Hash, theirs.Others));
            }
            else
            {
                var theirs = await CopyRows.HashAsync(to, write, table, columns, ct);
                checks.Add(new CopyCheck(table.Name, mine.Rows, mine.Hash, theirs.Rows, theirs.Hash));
            }
        }

        now("-");
        // 4. the sealed values open with the key of this server, in the target as it will be
        var sealedOnes = await OpenSealedAsync(to, write, box, ct);
        var (outsidePeople, outsideConnections) = reverse ? (0L, 0L) : await CopyRows.OutsideAsync(from, read, ct);
        var report = new CopyReport(null, checks, sealedOnes, outsidePeople, outsideConnections);
        if (report.Ok) await write.CommitAsync(ct);
        else await write.RollbackAsync(ct);
        return report;
    }

    private static CopyReport Refused(string code) => new(code, [], new CopySealed(0, 0));

    /// <summary>Opens every sealed place of the copied tables with the box (the places of <see cref="SealedColumns"/>).</summary>
    private static async Task<CopySealed> OpenSealedAsync(NpgsqlConnection conn, NpgsqlTransaction tx, SecretBox box, CancellationToken ct)
    {
        if (box is null) return new CopySealed(0, 0);
        int total = 0, bad = 0;
        var copied = CopyPlan.Tables.Select(t => t.Name).ToHashSet(StringComparer.Ordinal);
        foreach (var place in SealedColumns.All.Where(p => copied.Contains(p.Table) && p.Table != "instance_settings"))
        {
            await using var cmd = new NpgsqlCommand(place.Sql, conn, tx);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                (byte[] Sealed, Guid Owner)? value;
                try { value = place.Read(r); }
                catch (Exception e) when (e is FormatException or InvalidCastException) { total++; bad++; continue; }
                if (value is not { } v) continue;
                total++;
                if (box.Decrypt(v.Sealed, v.Owner) is null) bad++;
            }
        }
        return new CopySealed(total, bad);
    }
}
