using System.Security.Cryptography;
using System.Text;
using Base.Accounts;
using Base.Data;
using Npgsql;

namespace JulOS.Tools;

/// <summary>A request in the database, with everything the door and the person's pages need but the values (they are sealed in the row and only <see cref="ToolProposals.ValuesAsync"/> opens them).</summary>
public sealed record ProposalRow(Guid Id, Guid UserId, Guid? ClientId, string ClientName, Guid AppId, string AppName, string Tool, string? Title, string Danger, string Fingerprint, string? Preview, string? Reason, string? Chat,
    string State, bool Gone, bool ValuesTaken, string? ResultCode, DateTimeOffset CreatedAt, DateTimeOffset? DecidedAt, DateTimeOffset? UsableUntil, DateTimeOffset? UsedAt, bool Card = false, bool GoesOut = false)
{
    public Approval ToApproval() => new(Id, ClientName, AppName, Tool, Title, Danger, State, Gone, Chat is not null, ResultCode, CreatedAt, DecidedAt, UsableUntil);
}

public enum ProposalAdd { Created, Existing, Limit }

/// <summary>
/// The approval requests of the agents (table <c>tool_proposals</c>; moved from the old <c>ToolProposalStore</c>): a write an agent asks the person to approve. Title, preview and reason are text the AI app relayed from the app and the agent: shown as such, never
/// trusted. The values are sealed with the key of the server, bound to the row's id, and wiped as soon as nobody needs them any more. Every state change is conditional (only from one state), so a double tap, an expiry at the same moment or two calls of the AI
/// app do nothing twice. A person sees only their own rows (<c>user_id</c>), the key door only the rows of the client that asks. Every method works inside the transaction of its service.
/// </summary>
public sealed class ToolProposals(SecretBox box)
{
    /// <summary>Waiting requests per client and per person, and new requests per client per hour (counted inside the insert, under a lock of the person).</summary>
    public const int MaxWaitingPerClient = 20, MaxWaitingPerPerson = 60, MaxNewPerClientPerHour = 60;       // decision 147: once a chat has read foreign text EVERY change asks, so an agent with several chats asks often
    /// <summary>Finished requests kept per person; waiting, approved and used ones are never pruned.</summary>
    public const int Keep = 500;
    /// <summary>After Allow the request must be used within this time, or it expires ("Not run"). A used request whose end never came is marked failed after the second time.</summary>
    public static readonly TimeSpan UsableFor = TimeSpan.FromMinutes(5), NoEndAfter = TimeSpan.FromMinutes(15);
    public const int MaxArgumentsBytes = 64 * 1024, MaxPreview = 4096, MaxReason = 200, MaxTitle = 80;

    public const string Columns = "id, user_id, client_id, client_name, app_id, app_name, tool, title, danger, fingerprint, preview, reason, chat, state, gone, values_taken, result_code, created_at, decided_at, usable_until, used_at, card, goes_out";

    public static ProposalRow Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetGuid(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.GetString(3), r.GetGuid(4), r.GetString(5), r.GetString(6), r.TextOrNull(7), r.GetString(8), r.GetString(9),
        r.TextOrNull(10), r.TextOrNull(11), r.TextOrNull(12), r.GetString(13), r.GetBoolean(14), r.GetBoolean(15), r.TextOrNull(16), r.Time(17),
        r.IsDBNull(18) ? null : r.Time(18), r.IsDBNull(19) ? null : r.Time(19), r.IsDBNull(20) ? null : r.Time(20), r.GetBoolean(21), r.GetBoolean(22));

    private static string? Cut(string? s, int max) => s is null ? null : s.Length <= max ? s : s[..max];

    // ---- make ----

    /// <summary>
    /// Stores a waiting request. The same values already waiting or approved for this client and app give <see cref="ProposalAdd.Existing"/> (the same row, no new push): the agent asked again, so it is waiting again and "gone" is cleared; a waiting row takes the stricter mark and the chat of the latest call, an approved routine row is cancelled when the ask says dangerous (a new request follows). The limits are counted and the
    /// row inserted under a lock of the person (<c>pg_advisory_xact_lock</c>), so two calls at once cannot both pass: under READ COMMITTED a count and an insert alone would let parallel calls each see room.
    /// </summary>
    public async ValueTask<(ProposalAdd Result, ProposalRow? Row)> AddAsync(SqlTx tx, Guid userId, Guid clientId, string clientName, Guid appId, string appName, string tool, string? title, string danger, string fingerprint,
        string argumentsJson, string? preview, string? reason, string? chat, bool goesOut, DateTimeOffset now, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        await tx.ExecAsync("select pg_advisory_xact_lock(hashtextextended($1::text, 0))", ct, userId);
        // the same values asked again as DANGEROUS while a routine yes already stands: that yes was given for a mark that is gone, so it ends and the person is asked again (a new request, a new notice)
        if (danger == "dangerous")
            await tx.ExecAsync("update tool_proposals set state = 'cancelled', result_code = 'danger_changed', args_sealed = null, decided_at = $5 where client_id = $1 and app_id = $2 and tool = $3 and fingerprint = $4 and state = 'approved' and danger <> 'dangerous'", ct, clientId, appId, tool, fingerprint, now);
        // the same values asked again as going to the outside while a card's yes stands: a card is no yes for such a call (decision 147), so it ends and the person is asked with the sheet
        if (goesOut)
            await tx.ExecAsync("update tool_proposals set state = 'cancelled', result_code = 'goes_out', args_sealed = null, decided_at = $5 where client_id = $1 and app_id = $2 and tool = $3 and fingerprint = $4 and state = 'approved' and card", ct, clientId, appId, tool, fingerprint, now);
        // a request that waits is the same request asked again: it is waiting again ("gone" is cleared), and it takes the STRICTER mark (never a quiet downgrade from dangerous) and the chat of the latest call, because that is the chat that waits now
        var have = await tx.QueryAsync($"""
            update tool_proposals set gone = false, danger = case when $5 = 'dangerous' then 'dangerous' else danger end, chat = case when state = 'waiting' then $6 else chat end,
                goes_out = goes_out or $7, reason = case when state = 'waiting' then coalesce($8, reason) else reason end
            where client_id = $1 and app_id = $2 and tool = $3 and fingerprint = $4 and state in ('waiting', 'approved') returning {Columns}
            """, Read, ct, clientId, appId, tool, fingerprint, danger, chat, goesOut, Cut(reason, MaxReason));
        if (have.Count == 1) return (ProposalAdd.Existing, have[0]);
        var made = await tx.QueryAsync($"""
            insert into tool_proposals (id, user_id, client_id, client_name, app_id, app_name, tool, title, danger, fingerprint, args_sealed, preview, reason, chat, state, created_at, goes_out)
            select $1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12, $13, $14, 'waiting', $15, $20
            where (select count(*) from tool_proposals where client_id = $3 and state = 'waiting') < $16
              and (select count(*) from tool_proposals where user_id = $2 and state = 'waiting') < $17
              and (select count(*) from tool_proposals where client_id = $3 and created_at > $18 and not card) < $19
            returning {Columns}
            """, Read, ct, id, userId, clientId, Cut(clientName, 60)!, appId, Cut(appName, 80)!, tool, Cut(title, MaxTitle), danger, fingerprint, box.Encrypt(argumentsJson, id), Cut(preview, MaxPreview), Cut(reason, MaxReason), chat, now,
            MaxWaitingPerClient, MaxWaitingPerPerson, now - TimeSpan.FromHours(1), MaxNewPerClientPerHour, goesOut);
        if (made.Count == 0) return (ProposalAdd.Limit, null);
        await tx.ExecAsync("""
            delete from tool_proposals where user_id = $1 and state not in ('waiting', 'approved', 'used')
              and id not in (select id from tool_proposals where user_id = $1 and state not in ('waiting', 'approved', 'used') order by created_at desc limit $2)
            """, ct, userId, Keep);
        return (ProposalAdd.Created, made[0]);
    }

    // ---- read ----

    /// <summary>The statements of the person's lists, for a batch: open = waiting, approved and used ones; else the finished ones.</summary>
    public static string ListSql(bool open) => $"select {Columns} from tool_proposals where user_id = $1 and (state in ('waiting', 'approved', 'used')) = {(open ? "true" : "false")} order by (state = 'waiting') desc, created_at desc limit $2";

    public static async ValueTask<ProposalRow?> GetAsync(SqlTx tx, Guid userId, Guid id, CancellationToken ct) =>
        (await tx.QueryAsync($"select {Columns} from tool_proposals where id = $1 and user_id = $2", Read, ct, id, userId)).FirstOrDefault();

    public static async ValueTask<ProposalRow?> GetForClientAsync(SqlTx tx, Guid clientId, Guid id, CancellationToken ct) =>
        (await tx.QueryAsync($"select {Columns} from tool_proposals where id = $1 and client_id = $2", Read, ct, id, clientId)).FirstOrDefault();

    /// <summary>The values as JSON text for the person's sheet, from the sealed bytes of a request that waits or is approved (the read of the sheet fetches them). Null: cannot be opened (another key, another row).</summary>
    public string? Open(byte[] sealedValues, Guid id) => box.Decrypt(sealedValues, id);

    // ---- the person decides ----

    private static bool SameText(string a, string b) => CryptographicOperations.FixedTimeEquals(Encoding.UTF8.GetBytes(a), Encoding.UTF8.GetBytes(b));

    /// <summary>
    /// Allow: a waiting request becomes approved, usable for 5 minutes, only when the fingerprint the sheet echoed is the stored one (fixed-time compare), the request is this person's and it still has a client. Null: not waiting (a second tap), not this person's, or another fingerprint.
    /// </summary>
    public static async ValueTask<ProposalRow?> ApproveAsync(SqlTx tx, Guid userId, Guid id, string fingerprint, DateTimeOffset now, CancellationToken ct)
    {
        if (await GetAsync(tx, userId, id, ct) is not { State: "waiting", ClientId: not null } row || !SameText(row.Fingerprint, fingerprint)) return null;
        return (await tx.QueryAsync($"update tool_proposals set state = 'approved', decided_at = $3, usable_until = $4 where id = $1 and user_id = $2 and state = 'waiting' and fingerprint = $5 and client_id is not null returning {Columns}",
            Read, ct, id, userId, now, now + UsableFor, row.Fingerprint)).FirstOrDefault();
    }

    /// <summary>
    /// The yes of a suggestion card (decision 110): a waiting request of this person becomes approved at once, usable for 5 minutes, marked <c>card</c> (its statement says via "card"). It is the same request the same call stored a moment ago, so no fingerprint is echoed.
    /// Null: not waiting, not this person's, or no client any more. A request approved this way no longer counts toward the new requests per hour (the person's own limit of card presses does).
    /// </summary>
    public static async ValueTask<ProposalRow?> ApproveByCardAsync(SqlTx tx, Guid userId, Guid id, DateTimeOffset now, CancellationToken ct) =>
        (await tx.QueryAsync($"update tool_proposals set state = 'approved', decided_at = $3, usable_until = $4, card = true where id = $1 and user_id = $2 and state = 'waiting' and client_id is not null returning {Columns}",
            Read, ct, id, userId, now, now + UsableFor)).FirstOrDefault();

    /// <summary>Deny: a waiting or approved (unused) request ends as denied and its values are wiped. Null: not this person's or not open.</summary>
    public static async ValueTask<ProposalRow?> DenyAsync(SqlTx tx, Guid userId, Guid id, DateTimeOffset now, CancellationToken ct) =>
        (await tx.QueryAsync($"update tool_proposals set state = 'denied', args_sealed = null, decided_at = $3 where id = $1 and user_id = $2 and state in ('waiting', 'approved') returning {Columns}", Read, ct, id, userId, now)).FirstOrDefault();

    /// <summary>Cancels the waiting and approved requests of a client (all of them, or only for one app): the level was lowered, the client was blocked or the agent was told to stop. Values wiped. How many.</summary>
    public static async ValueTask<int> CancelOpenAsync(SqlTx tx, Guid clientId, Guid? appId, string code, DateTimeOffset now, CancellationToken ct) =>
        await tx.ExecAsync("update tool_proposals set state = 'cancelled', result_code = $3, args_sealed = null, decided_at = $4 where client_id = $1 and ($2::uuid is null or app_id = $2) and state in ('waiting', 'approved')", ct, clientId, appId, code, now);

    /// <summary>Cancels the waiting and approved requests of every client for an app (the app was unlinked). Values wiped. How many.</summary>
    public static async ValueTask<int> CancelOpenOfAppAsync(SqlTx tx, Guid appId, string code, DateTimeOffset now, CancellationToken ct) =>
        await tx.ExecAsync("update tool_proposals set state = 'cancelled', result_code = $2, args_sealed = null, decided_at = $3 where app_id = $1 and state in ('waiting', 'approved')", ct, appId, code, now);

    // ---- the key door (one client) ----

    /// <summary>
    /// Takes the approval for exactly this call, once: one conditional update from approved to used, for the same person, client, app, tool and fingerprint, inside its 5 minutes. The values are wiped. Null: nothing to take (never approved, another call, used
    /// before, expired): the statement is then refused with a 409, never quietly given at a lower mode.
    /// </summary>
    public static async ValueTask<ProposalRow?> TakeApprovedAsync(SqlTx tx, Guid id, Guid userId, Guid clientId, Guid appId, string tool, string fingerprint, bool sheetOnly, DateTimeOffset now, CancellationToken ct) =>
        (await tx.QueryAsync($"update tool_proposals set state = 'used', used_at = $2, args_sealed = null where id = $1 and state = 'approved' and usable_until > $2 and user_id = $3 and client_id = $4 and app_id = $5 and tool = $6 and fingerprint = $7 and not ($8 and card) returning {Columns}",
            Read, ct, id, now, userId, clientId, appId, tool, fingerprint, sheetOnly)).FirstOrDefault();

    /// <summary>The agent stopped waiting: marks an open request "gone" (an Allow still runs it). The request when it is this client's, else null.</summary>
    public static async ValueTask<ProposalRow?> MarkGoneAsync(SqlTx tx, Guid clientId, Guid id, CancellationToken ct)
    {
        await tx.ExecAsync("update tool_proposals set gone = true where id = $1 and client_id = $2 and state in ('waiting', 'approved')", ct, id, clientId);
        return await GetForClientAsync(tx, clientId, id, ct);
    }

    /// <summary>The approved values of an "agent gone" request for the AI app's worker: once, own client only, only while approved and inside its 5 minutes. They are wiped in the same step. Null: not this client's, not gone, not approved, expired or taken before.</summary>
    public async ValueTask<(string Tool, string Arguments)?> TakeValuesAsync(SqlTx tx, Guid clientId, Guid id, DateTimeOffset now, CancellationToken ct)
    {
        // RETURNING gives the row as it is AFTER the update (the value wiped), so the old value is read from the same row in the same statement, locked
        var rows = await tx.QueryAsync("""
            update tool_proposals p set values_taken = true, args_sealed = null
            from (select id, args_sealed from tool_proposals where id = $1 for update) o
            where p.id = o.id and p.client_id = $2 and p.gone and p.state = 'approved' and p.usable_until > $3 and not p.values_taken and o.args_sealed is not null
            returning o.args_sealed, p.tool
            """, r => (r.GetFieldValue<byte[]>(0), r.GetString(1)), ct, id, clientId, now);
        return rows is [var (sealedValues, tool)] && box.Decrypt(sealedValues, id) is { } json ? (tool, json) : null;
    }

    /// <summary>The AI app is done: waiting or approved becomes cancelled, used becomes done (code <c>ok</c>) or failed. Values wiped. Null: not this client's, or finished already (the first end counts).</summary>
    public static async ValueTask<ProposalRow?> EndAsync(SqlTx tx, Guid clientId, Guid id, string code, DateTimeOffset now, CancellationToken ct) =>
        (await tx.QueryAsync($"""
            update tool_proposals set
              state = case when state = 'used' then (case when $3 = 'ok' then 'done' else 'failed' end) else 'cancelled' end,
              result_code = $3, args_sealed = null, decided_at = coalesce(decided_at, $4)
            where id = $1 and client_id = $2 and state in ('waiting', 'approved', 'used') returning {Columns}
            """, Read, ct, id, clientId, code, now)).FirstOrDefault();

    // ---- the minute ----

    /// <summary>
    /// Approved requests not used inside their 5 minutes become expired ("Not run"); used ones without an end for 15 minutes become failed (<c>no_end</c>); a request whose client is gone can never be used; the values of every finished request are wiped. A
    /// waiting request never expires. How many rows changed state.
    /// </summary>
    public static async ValueTask<int> SweepAsync(SqlTx tx, DateTimeOffset now, CancellationToken ct)
    {
        var changed = await tx.ExecAsync("update tool_proposals set state = 'expired', args_sealed = null, decided_at = $1 where state = 'approved' and usable_until <= $1", ct, now);
        changed += await tx.ExecAsync("update tool_proposals set state = 'cancelled', result_code = 'client_gone', args_sealed = null, decided_at = $1 where state in ('waiting', 'approved') and client_id is null", ct, now);
        changed += await tx.ExecAsync("update tool_proposals set state = 'failed', result_code = 'no_end' where state = 'used' and used_at <= $1", ct, now - NoEndAfter);
        await tx.ExecAsync("update tool_proposals set args_sealed = null where args_sealed is not null and state not in ('waiting', 'approved')", ct);
        return changed;
    }
}
