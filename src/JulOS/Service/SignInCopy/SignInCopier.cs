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
/// <item>a target that already holds a person is refused (<c>target_has_people</c>) unless <c>replace</c> is given, which first takes away what the copy owns in it;</item>
/// <item>every table is copied row for row (sealed values as the bytes they are), and its rows are counted and hashed on both sides (<see cref="CopyRows"/>);</item>
/// <item>the sequences stand behind the copied numbers; the sealed values of the copied tables are opened with the key of this server (a key that does not fit is a failure: the service would hold values it cannot read);</item>
/// <item>every table has the same count and hash on both sides, else everything is taken back.</item>
/// </list>
/// The direction decides one thing: toward the service the tables the copy owns are emptied and written again (the service's database holds nothing else of the people); toward JulOS (<c>--reverse</c>, the way back of step 5) the rows of the tables
/// that other tables of JulOS hang on by <c>on delete cascade</c> (<see cref="CopyTable.Root"/>: the people and the apps) are written over by their key and never deleted, so no host, grant, tool or vault row of JulOS is lost with them; rows of those tables
/// that the other side does not have stay, and the check then names the table (the copy is taken back).
/// </summary>
public static class SignInCopier
{
    public static async Task<CopyReport> RunAsync(NpgsqlDataSource source, NpgsqlDataSource target, bool replace, bool reverse, SecretBox? box, CancellationToken ct = default)
    {
        await using var from = await source.OpenConnectionAsync(ct);
        await using var to = await target.OpenConnectionAsync(ct);
        await using var read = await CopyRows.BeginReadAsync(from, ct);
        await using var write = await CopyRows.BeginWriteAsync(to, ct);

        // 0. two ends that are one database are refused: the copy empties what it writes into and would read nothing (compared by what the server says, not by the strings of the connections);
        //    and the sign-in service's end never holds a table that only JulOS has (the end that is JulOS is the target of the way back, and the source of the way forward)
        if (await CopyRows.IdentityAsync(from, read, ct) == await CopyRows.IdentityAsync(to, write, ct)) return Refused("same_database");
        if (await CopyRows.HoldsJulosTablesAsync(reverse ? from : to, reverse ? read : write, ct)) return Refused(reverse ? "source_is_julos" : "target_is_julos");

        // 1. the tables are there and agree
        var layout = new Dictionary<string, (List<CopyColumn> Columns, List<string> Key)>();
        foreach (var table in CopyPlan.Tables)
        {
            var mine = await CopyRows.ColumnsAsync(from, read, table.Name, ct);
            var theirs = await CopyRows.ColumnsAsync(to, write, table.Name, ct);
            if (mine is null) return Refused("source_not_ready:" + table.Name);
            if (theirs is null) return Refused("target_not_ready:" + table.Name);
            if (!CopyRows.Same(mine, theirs)) return Refused("schema_differs:" + table.Name);
            layout[table.Name] = (theirs, await CopyRows.KeyAsync(to, write, table.Name, ct));
        }

        // 2. a target with people is refused, or replaced on purpose; whatever else the copy owns in it (a signing key or a setting that a start of the service wrote) is taken away too:
        //    toward the service everything the copy owns goes (the children first); toward JulOS only what nothing else of JulOS hangs on
        if (await CopyRows.HasPeopleAsync(to, write, ct) && !replace) return Refused("target_has_people");
        foreach (var table in CopyPlan.Tables.Reverse())
            if (!(reverse && table.Root)) await CopyRows.DeleteAsync(to, write, table, ct);

        // 3. the rows, table by table
        var checks = new List<CopyCheck>();
        foreach (var table in CopyPlan.Tables)
        {
            var (columns, key) = layout[table.Name];
            var batch = new List<string>(CopyRows.Batch);
            await foreach (var row in CopyRows.ReadAsync(from, read, table, columns, ct))
            {
                batch.Add(row);
                if (batch.Count >= CopyRows.Batch) await CopyRows.WriteAsync(to, write, table, columns, reverse && table.Root ? key : null, batch, ct);
            }
            await CopyRows.WriteAsync(to, write, table, columns, reverse && table.Root ? key : null, batch, ct);
            foreach (var column in columns.Where(c => c.Sequence is not null)) await CopyRows.FixSequenceAsync(to, write, table, column, ct);
            var mine = await CopyRows.HashAsync(from, read, table, columns, ct);
            var theirs = await CopyRows.HashAsync(to, write, table, columns, ct);
            checks.Add(new CopyCheck(table.Name, mine.Rows, mine.Hash, theirs.Rows, theirs.Hash));
        }

        // 4. the sealed values open with the key of this server, in the target as it will be
        var sealedOnes = await OpenSealedAsync(to, write, box, ct);
        var report = new CopyReport(null, checks, sealedOnes);
        if (report.Ok) await write.CommitAsync(ct);
        else await write.RollbackAsync(ct);
        return report;
    }

    private static CopyReport Refused(string code) => new(code, [], new CopySealed(false, 0, 0));

    /// <summary>Opens every sealed place of the copied tables with the box (the places of <see cref="SealedColumns"/>); without a box nothing is looked at.</summary>
    private static async Task<CopySealed> OpenSealedAsync(NpgsqlConnection conn, NpgsqlTransaction tx, SecretBox? box, CancellationToken ct)
    {
        if (box is null) return new CopySealed(false, 0, 0);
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
        return new CopySealed(true, total, bad);
    }
}
