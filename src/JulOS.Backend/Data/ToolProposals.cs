using System.Security.Cryptography;
using System.Text;
using JulOS.Backend.Logic;
using Npgsql;

namespace JulOS.Backend.Data;

/// <summary>
/// A write an agent asks the person to approve (table tool_proposals, docs/TOOL-STATEMENTS.md). State: waiting, approved, used, done, failed, denied, expired, cancelled. Title, preview and reason are text the AI app relayed from the app and the agent:
/// shown as such, never trusted. The values (arguments) are not in this record: they are sealed in the row and only <see cref="ToolProposalStore.ValuesAsync"/> opens them.
/// </summary>
public sealed record ToolProposal(Guid Id, Guid UserId, Guid? ClientId, string ClientName, Guid LinkId, string AppName, string Tool, string? Title, string Danger, string Fingerprint, string? Preview, string? Reason,
    string State, bool Gone, bool Stp, bool ValuesTaken, string? ResultCode, string? Notified, DateTimeOffset CreatedAt, DateTimeOffset? DecidedAt, DateTimeOffset? UsableUntil, DateTimeOffset? UsedAt);

public enum ProposalAdd { Created, Existing, Limit }

/// <summary>
/// The approval requests of the agents. Every state change is conditional (only from one state), so a double tap, an expiry at the same time or two calls of the AI app do nothing twice. A person sees only their own rows; the key door sees only the rows of
/// the client that is asking. The values are sealed with the server key, bound to the row's id, and wiped as soon as nobody needs them any more (used, fetched by the worker, denied, cancelled, expired).
/// </summary>
public sealed class ToolProposalStore(NpgsqlDataSource db, SecretBox box, TimeProvider time)
{
    /// <summary>Waiting requests per client and per person, and new requests per client per hour (checked inside the insert).</summary>
    public const int MaxWaitingPerClient = 5, MaxWaitingPerPerson = 20, MaxNewPerClientPerHour = 10;
    /// <summary>Finished requests kept per person; waiting, approved and used ones are never pruned.</summary>
    public const int Keep = 500;
    /// <summary>After Allow the request must be used within this time, or it expires ("Not run").</summary>
    public static readonly TimeSpan UsableFor = TimeSpan.FromMinutes(5);
    /// <summary>A used request whose end never came is marked failed after this time.</summary>
    public static readonly TimeSpan NoEndAfter = TimeSpan.FromMinutes(15);
    public const int MaxArgumentsBytes = 8 * 1024, MaxPreview = 4096, MaxReason = 200, MaxTitle = 80;

    private const string Columns = "id, user_id, client_id, client_name, link_id, app_name, tool, title, danger, fingerprint, preview, reason, state, gone, stp, values_taken, result_code, notified, created_at, decided_at, usable_until, used_at";

    private static ToolProposal Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3), r.GetGuid(4), r.GetString(5), r.GetString(6),
        r.IsDBNull(7) ? null : r.GetString(7), r.GetString(8), r.GetString(9), r.IsDBNull(10) ? null : r.GetString(10), r.IsDBNull(11) ? null : r.GetString(11), r.GetString(12), r.GetBoolean(13), r.GetBoolean(14), r.GetBoolean(15),
        r.IsDBNull(16) ? null : r.GetString(16), r.IsDBNull(17) ? null : r.GetString(17), r.GetFieldValue<DateTimeOffset>(18), r.IsDBNull(19) ? null : r.GetFieldValue<DateTimeOffset>(19),
        r.IsDBNull(20) ? null : r.GetFieldValue<DateTimeOffset>(20), r.IsDBNull(21) ? null : r.GetFieldValue<DateTimeOffset>(21));

    private static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];

    public bool CanSeal => box.Enabled;

    // ---------------------------------------------------------------- make

    /// <summary>
    /// Stores a waiting request. The same values already waiting or approved for this client and app give <see cref="ProposalAdd.Existing"/> (the same row, no new push): the agent asked again, so it is waiting again and "gone" is cleared.
    /// The limits (5 waiting per client, 20 per person, 10 new per client per hour) are counted and the row inserted in one transaction that holds an advisory lock on the person (<c>pg_advisory_xact_lock</c>), so two calls at once cannot both pass:
    /// under READ COMMITTED a count and an insert alone would let parallel calls each see room. The lock is per person, so other people are never made to wait.
    /// </summary>
    public async Task<(ProposalAdd Result, ToolProposal? Row)> AddAsync(Guid userId, Guid clientId, string clientName, Guid linkId, string appName, string tool, string? title, string danger, string fingerprint,
        string argumentsJson, string? preview, string? reason, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var id = Guid.NewGuid();
        var sealedArgs = box.Encrypt(argumentsJson, id);
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        await using (var lockCmd = conn.Cmd(tx, "select pg_advisory_xact_lock(hashtextextended($1::text, 0))", userId)) await lockCmd.ExecuteNonQueryAsync(ct);
        if (await ExistingAsync(conn, tx, clientId, linkId, tool, fingerprint, ct) is { } have) { await tx.CommitAsync(ct); return (ProposalAdd.Existing, have); }
        ToolProposal created;
        await using (var ins = conn.Cmd(tx, $"""
            insert into tool_proposals (id, user_id, client_id, client_name, link_id, app_name, tool, title, danger, fingerprint, args_sealed, preview, reason, state, created_at)
            select $1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, 'waiting', $14
            where (select count(*) from tool_proposals where client_id = $3 and state = 'waiting') < $15
              and (select count(*) from tool_proposals where user_id = $2 and state = 'waiting') < $16
              and (select count(*) from tool_proposals where client_id = $3 and created_at > $17) < $18
            returning {Columns}
            """, id, userId, clientId, Cut(clientName, 60)!, linkId, Cut(appName, 80)!, tool, Cut(title, MaxTitle), danger, fingerprint, sealedArgs, Cut(preview, MaxPreview), Cut(reason, MaxReason), now,
            MaxWaitingPerClient, MaxWaitingPerPerson, now - TimeSpan.FromHours(1), MaxNewPerClientPerHour))
        await using (var made = await ins.ExecuteReaderAsync(ct))
        {
            if (!await made.ReadAsync(ct)) { await made.DisposeAsync(); await tx.CommitAsync(ct); return (ProposalAdd.Limit, null); }
            created = Read(made);                     // read on this connection: asking the pool for a second one while this one is held could starve it under load
        }
        await using (var prune = conn.Cmd(tx, """
            delete from tool_proposals where user_id = $1 and state not in ('waiting', 'approved', 'used')
              and id not in (select id from tool_proposals where user_id = $1 and state not in ('waiting', 'approved', 'used') order by created_at desc limit $2)
            """, userId, Keep)) await prune.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return (ProposalAdd.Created, created);
    }

    private static async Task<ToolProposal?> ExistingAsync(NpgsqlConnection conn, NpgsqlTransaction tx, Guid clientId, Guid linkId, string tool, string fingerprint, CancellationToken ct)
    {
        await using var cmd = conn.Cmd(tx, $"update tool_proposals set gone = false where client_id = $1 and link_id = $2 and tool = $3 and fingerprint = $4 and state in ('waiting', 'approved') returning {Columns}", clientId, linkId, tool, fingerprint);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    // ---------------------------------------------------------------- read

    /// <summary>A request of this person, or null (another person's request is "not there", the admin's too).</summary>
    public async Task<ToolProposal?> GetAsync(Guid userId, Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($"select {Columns} from tool_proposals where id = $1 and user_id = $2", id, userId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    /// <summary>A request of this client, or null (another client's request is "not there").</summary>
    public async Task<ToolProposal?> GetForClientAsync(Guid clientId, Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($"select {Columns} from tool_proposals where id = $1 and client_id = $2", id, clientId);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    /// <summary>The person's requests, newest first. open: waiting, approved and used ones; else the finished ones.</summary>
    public async Task<IReadOnlyList<ToolProposal>> ListAsync(Guid userId, bool open, int limit, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($"select {Columns} from tool_proposals where user_id = $1 and (state in ('waiting', 'approved', 'used')) = $2 order by created_at desc limit $3", userId, open, Math.Clamp(limit, 1, 100));
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<ToolProposal>();
        while (await r.ReadAsync(ct)) list.Add(Read(r));
        return list;
    }

    /// <summary>The values of a request as JSON text (for the sheet of the person, while it waits or is approved). Null: wiped, or cannot be opened.</summary>
    public async Task<string?> ValuesAsync(Guid userId, Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("select args_sealed from tool_proposals where id = $1 and user_id = $2 and state in ('waiting', 'approved')", id, userId);
        return await cmd.ExecuteScalarAsync(ct) is byte[] sealedArgs ? box.Decrypt(sealedArgs, id) : null;
    }

    // ---------------------------------------------------------------- the person decides

    /// <summary>
    /// Allow: moves a waiting request to approved, usable for 5 minutes, only when the fingerprint the sheet echoed is the stored one (fixed-time compare), the request is this person's, and it still has a client. <paramref name="stp"/>: the Allow used
    /// a fresh second factor. Null: not waiting (a second tap), not this person's, or another fingerprint. The caller checks the level and the client's state first.
    /// </summary>
    public async Task<ToolProposal?> ApproveAsync(Guid userId, Guid id, string fingerprint, bool stp, CancellationToken ct = default)
    {
        if (await GetAsync(userId, id, ct) is not { State: "waiting", ClientId: not null } row) return null;
        if (!SameText(row.Fingerprint, fingerprint)) return null;
        var now = time.GetUtcNow();
        await using var cmd = db.Cmd($"update tool_proposals set state = 'approved', stp = $3, decided_at = $4, usable_until = $5 where id = $1 and user_id = $2 and state = 'waiting' and fingerprint = $6 and client_id is not null returning {Columns}",
            id, userId, stp, now, now + UsableFor, row.Fingerprint);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    private static bool SameText(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    /// <summary>Deny: a waiting or approved (unused) request ends as denied and its values are wiped. Null: not this person's or not open.</summary>
    public async Task<ToolProposal?> DenyAsync(Guid userId, Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($"update tool_proposals set state = 'denied', args_sealed = null, decided_at = $3 where id = $1 and user_id = $2 and state in ('waiting', 'approved') returning {Columns}", id, userId, time.GetUtcNow());
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    /// <summary>
    /// Cancels the waiting and approved requests of a client (all of them, or only for one app): the level was lowered, the client was blocked or deleted, or the agent was told to stop. Values wiped. Returns how many.
    /// </summary>
    public async Task<int> CancelOpenAsync(Guid clientId, Guid? linkId, string code, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update tool_proposals set state = 'cancelled', result_code = $3, args_sealed = null, decided_at = $4 where client_id = $1 and ($2::uuid is null or link_id = $2) and state in ('waiting', 'approved')", clientId, linkId, code, time.GetUtcNow());
        return await cmd.ExecuteNonQueryAsync(ct);
    }

    // ---------------------------------------------------------------- the key door (one client)

    /// <summary>
    /// Takes the approval for exactly this call, once: one conditional update from approved to used, for the same person, client, app, tool and fingerprint, inside its 5 minutes. The values are wiped (nobody needs them any more). Null: nothing to take
    /// (never approved, another call, used before, expired): the statement is then refused with a 409, never quietly given at a lower mode.
    /// </summary>
    public async Task<ToolProposal?> TakeApprovedAsync(Guid id, Guid userId, Guid clientId, Guid linkId, string tool, string fingerprint, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        await using var cmd = db.Cmd($"update tool_proposals set state = 'used', used_at = $2, args_sealed = null where id = $1 and state = 'approved' and usable_until > $2 and user_id = $3 and client_id = $4 and link_id = $5 and tool = $6 and fingerprint = $7 returning {Columns}",
            id, now, userId, clientId, linkId, tool, fingerprint);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    /// <summary>The agent stopped waiting (its call ended): marks an open request "gone". Allow still runs it. Returns the request when it is this client's, else null.</summary>
    public async Task<ToolProposal?> MarkGoneAsync(Guid clientId, Guid id, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update tool_proposals set gone = true where id = $1 and client_id = $2 and state in ('waiting', 'approved')", id, clientId);
        await cmd.ExecuteNonQueryAsync(ct);
        return await GetForClientAsync(clientId, id, ct);
    }

    /// <summary>
    /// The approved values of an "agent gone" request, for the AI app's worker: once, own client only, only while approved and inside its 5 minutes. They are wiped at the same moment (unsealed for that one use only); the statement that follows
    /// carries the fingerprint, which the worker computes again from these values. Null: not this client's, not gone, not approved, expired, or taken before.
    /// </summary>
    public async Task<(string Tool, string Arguments)?> TakeValuesAsync(Guid clientId, Guid id, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        await using var conn = await db.OpenConnectionAsync(ct);
        await using var tx = await conn.BeginTransactionAsync(ct);
        byte[]? sealedArgs; string tool;
        await using (var sel = conn.Cmd(tx, "select args_sealed, tool from tool_proposals where id = $1 and client_id = $2 and gone and state = 'approved' and usable_until > $3 and not values_taken and args_sealed is not null for update", id, clientId, now))
        await using (var r = await sel.ExecuteReaderAsync(ct))
        {
            if (!await r.ReadAsync(ct)) return null;
            sealedArgs = r.GetFieldValue<byte[]>(0); tool = r.GetString(1);
        }
        await using (var up = conn.Cmd(tx, "update tool_proposals set values_taken = true, args_sealed = null where id = $1", id)) await up.ExecuteNonQueryAsync(ct);
        await tx.CommitAsync(ct);
        return box.Decrypt(sealedArgs, id) is { } json ? (tool, json) : null;
    }

    /// <summary>
    /// The AI app is done with a request. waiting or approved becomes cancelled; used becomes done (code <c>ok</c>) or failed (any other code). Values wiped. Null: not this client's, or already finished (the first end counts).
    /// </summary>
    public async Task<ToolProposal?> EndAsync(Guid clientId, Guid id, string code, CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        await using var cmd = db.Cmd($"""
            update tool_proposals set
              state = case when state = 'used' then (case when $3 = 'ok' then 'done' else 'failed' end) else 'cancelled' end,
              result_code = $3, args_sealed = null, decided_at = coalesce(decided_at, $4)
            where id = $1 and client_id = $2 and state in ('waiting', 'approved', 'used') returning {Columns}
            """, id, clientId, code, now);
        await using var r = await cmd.ExecuteReaderAsync(ct);
        return await r.ReadAsync(ct) ? Read(r) : null;
    }

    // ---------------------------------------------------------------- the minute worker

    /// <summary>
    /// Approved requests not used inside their 5 minutes become expired ("Not run"); used requests without an end for 15 minutes become failed (<c>no_end</c>); the values of every finished request are wiped. A request that is waiting never expires.
    /// Returns how many rows changed state.
    /// </summary>
    public async Task<int> TickAsync(CancellationToken ct = default)
    {
        var now = time.GetUtcNow();
        var changed = 0;
        await using (var a = db.Cmd("update tool_proposals set state = 'expired', args_sealed = null, decided_at = $1 where state = 'approved' and usable_until <= $1", now)) changed += await a.ExecuteNonQueryAsync(ct);
        // a request whose client is gone (the app was unlinked, the access deleted) can never be approved or used
        await using (var g = db.Cmd("update tool_proposals set state = 'cancelled', result_code = 'client_gone', args_sealed = null, decided_at = $1 where state in ('waiting', 'approved') and client_id is null", now)) changed += await g.ExecuteNonQueryAsync(ct);
        await using (var b = db.Cmd("update tool_proposals set state = 'failed', result_code = 'no_end' where state = 'used' and used_at <= $1", now - NoEndAfter)) changed += await b.ExecuteNonQueryAsync(ct);
        await using (var c = db.Cmd("update tool_proposals set args_sealed = null where args_sealed is not null and state not in ('waiting', 'approved')")) await c.ExecuteNonQueryAsync(ct);
        return changed;
    }

    /// <summary>Waiting requests whose push was held for the person's quiet hours, oldest first (the worker sends them when the quiet hours end).</summary>
    public async Task<IReadOnlyList<ToolProposal>> HeldAsync(CancellationToken ct = default)
    {
        await using var cmd = db.Cmd($"select {Columns} from tool_proposals where state = 'waiting' and notified = 'held' order by created_at");
        await using var r = await cmd.ExecuteReaderAsync(ct);
        var list = new List<ToolProposal>();
        while (await r.ReadAsync(ct)) list.Add(Read(r));
        return list;
    }

    /// <summary>Notes what became of the push (push, held, none, dropped).</summary>
    public async Task SetNotifiedAsync(Guid id, string notified, CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("update tool_proposals set notified = $2 where id = $1", id, notified);
        await cmd.ExecuteNonQueryAsync(ct);
    }
}
