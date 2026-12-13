using Base.Accounts;
using Base.Data;
using JulOS.Vault;
using Npgsql;

namespace JulOS.Import;

/// <summary>What the connections import did: written, left alone because the key was there, left out because the person is not in the new JulOS, and not written because the vault is full.</summary>
public sealed record ConnectionsReport(int Imported, int SkippedExists, int SkippedNoPerson, int FailedDecrypt, int SkippedFull);

/// <summary>
/// Writes the planned entries into the vault of the Remote app, in the transaction of its caller (SVC-01: it never opens or commits one). Every entry goes through <see cref="VaultStore.PutAsync"/> with the version 0 (create): an entry that is there is
/// NEVER overwritten, it is counted. Every statement names the app and the person (DATA-03).
/// </summary>
public static class ConnectionWriter
{
    public static async Task<ConnectionsReport> WriteAsync(NpgsqlConnection conn, NpgsqlTransaction tx, SecretBox box, Guid app, ConnectionPlan plan, IReadOnlySet<Guid> people, DateTimeOffset now, CancellationToken ct)
    {
        var sql = SqlTx.Over(conn, tx);
        int imported = 0, exists = 0, noPerson = 0, full = 0;
        foreach (var e in plan.Entries)
        {
            if (!people.Contains(e.UserId)) { noPerson++; continue; }
            var (outcome, _) = await VaultStore.PutAsync(sql, box, app, e.UserId, e.Key, 0, e.Json, now, ct);
            switch (outcome)
            {
                case VaultStore.Outcome.Done: imported++; break;
                case VaultStore.Outcome.Full: full++; break;
                default: exists++; break;          // Conflict: the key is there (any version)
            }
        }
        return new ConnectionsReport(imported, exists, noPerson, plan.FailedDecrypt, full);
    }
}
