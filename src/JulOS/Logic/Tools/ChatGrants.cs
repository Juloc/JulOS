using Base.Data;
using Npgsql;

namespace JulOS.Tools;

/// <summary>
/// The person's "yes for this chat" (table <c>tool_chat_grants</c>, decision 22): ALL normal tools of ONE app for ONE chat of ONE client, until the chat ends and 24 hours at most. The owner of the row is the person (<c>user_id</c>); every statement that changes
/// or reads one names it (DATA-03). The chat is the derived id the AI app sends (a hash of its session, never the session), compared as it is and written to nothing but this table and the statement that the base's tool door of the app writes to its own history.
/// A grant is never extended: an ended or expired one is gone for good and the person is asked again. Every method works inside the transaction of its service.
/// A grant has either NO tool (the normal grant: all normal tools of the app) or exactly ONE tool (a "For this session" of a dangerous tool the app marks as session-grantable, <see cref="ToolRules.SessionGrantable"/>, decision 121):
/// the two never stand for each other, so every method names the tool it means (null for the normal grant).
/// </summary>
public static class ChatGrants
{
    public const string Columns = "g.id, c.name, a.name, g.chat, g.created_at, g.expires_at, g.ended_at, g.ended_by, g.uses, g.last_used_at, g.tool";

    public static ChatGrant Read(NpgsqlDataReader r) => new(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.Time(4), r.Time(5), r.IsDBNull(6) ? null : r.Time(6), r.TextOrNull(7), r.GetInt32(8), r.IsDBNull(9) ? null : r.Time(9), r.TextOrNull(10));

    /// <summary>The statement of the person's list: the running ones first, then what ended in the last two days.</summary>
    public const string ListSql = $"""
        select {Columns} from tool_chat_grants g join tool_clients c on c.id = g.client_id join oidc_apps a on a.id = g.app_id
        where g.user_id = $1 and (g.ended_at is null and g.expires_at > $2 or g.created_at > $2 - interval '2 days')
        order by (g.ended_at is null and g.expires_at > $2) desc, g.created_at desc limit 50
        """;

    /// <summary>How many running grants the person has (the badge of the list).</summary>
    public const string CountSql = "select count(*)::int from tool_chat_grants where user_id = $1 and ended_at is null and expires_at > $2";

    /// <summary>
    /// The end of a valid grant for exactly this person, client, app and chat that still lasts at least <see cref="ToolRules.ChatMinimum"/>, or null. A grant that is nearly over is not used: the base refuses a chat that has ended, and the person is asked
    /// again instead of the agent meeting a refusal.
    /// </summary>
    public static async ValueTask<DateTimeOffset?> FindAsync(SqlTx tx, Guid userId, Guid clientId, Guid appId, string chat, string? tool, DateTimeOffset now, CancellationToken ct) =>
        (await tx.QueryAsync("select expires_at from tool_chat_grants where user_id = $1 and client_id = $2 and app_id = $3 and chat = $4 and tool is not distinct from $6 and ended_at is null and expires_at > $5",
            r => r.Time(0), ct, userId, clientId, appId, chat, now + ToolRules.ChatMinimum, tool)).Select(e => (DateTimeOffset?)e).FirstOrDefault();

    /// <summary>Counts a call that a grant stood for (the list shows how often it was used).</summary>
    public static async ValueTask UsedAsync(SqlTx tx, Guid userId, Guid clientId, Guid appId, string chat, string? tool, DateTimeOffset now, CancellationToken ct) =>
        await tx.ExecAsync("update tool_chat_grants set uses = uses + 1, last_used_at = $5 where user_id = $1 and client_id = $2 and app_id = $3 and chat = $4 and tool is not distinct from $6 and ended_at is null", ct, userId, clientId, appId, chat, now, tool);

    /// <summary>
    /// Gives the yes: all normal tools of this app for this chat of this client (<paramref name="tool"/> null), or the ONE tool of a session grant, for <see cref="ToolRules.ChatLife"/>. An expired grant of the same five is ended first (the unique index allows one open grant); a running one is kept as it is (the yes is never
    /// extended by asking again). Gives the end of the grant that is open now.
    /// </summary>
    public static async ValueTask<DateTimeOffset> GrantAsync(SqlTx tx, Guid userId, Guid clientId, Guid appId, string chat, string? tool, DateTimeOffset now, CancellationToken ct)
    {
        await tx.ExecAsync("update tool_chat_grants set ended_at = expires_at, ended_by = 'expired' where user_id = $1 and client_id = $2 and app_id = $3 and chat = $4 and tool is not distinct from $6 and ended_at is null and expires_at <= $5", ct, userId, clientId, appId, chat, now, tool);
        return (await tx.QueryAsync("""
            insert into tool_chat_grants (user_id, client_id, app_id, chat, created_at, expires_at, tool) values ($1, $2, $3, $4, $5, $5 + $6, $7)
            on conflict (user_id, client_id, app_id, chat, (coalesce(tool, ''))) where ended_at is null do update set chat = excluded.chat
            returning expires_at
            """, r => r.Time(0), ct, userId, clientId, appId, chat, now, ToolRules.ChatLife, tool))[0];
    }

    /// <summary>Ends one running grant of the person. False: not there, not theirs or already over.</summary>
    public static async ValueTask<bool> EndAsync(SqlTx tx, Guid userId, Guid id, DateTimeOffset now, CancellationToken ct) =>
        await tx.ExecAsync("update tool_chat_grants set ended_at = $3, ended_by = 'person' where id = $1 and user_id = $2 and ended_at is null and expires_at > $3", ct, id, userId, now) == 1;

    /// <summary>Ends every running grant of the person. How many.</summary>
    public static async ValueTask<int> EndAllAsync(SqlTx tx, Guid userId, DateTimeOffset now, CancellationToken ct) =>
        await tx.ExecAsync("update tool_chat_grants set ended_at = $2, ended_by = 'all' where user_id = $1 and ended_at is null and expires_at > $2", ct, userId, now);

    /// <summary>The chat ended (the AI app says so): every running grant of THIS client for this chat ends, in every app (<c>ended_by</c> chat_end). Not the person's, not another client's, not another chat's. How many.</summary>
    public static async ValueTask<int> EndForChatAsync(SqlTx tx, Guid clientId, string chat, DateTimeOffset now, CancellationToken ct) =>
        await tx.ExecAsync("update tool_chat_grants set ended_at = $3, ended_by = 'chat_end' where client_id = $1 and chat = $2 and ended_at is null and expires_at > $3", ct, clientId, chat, now);

    /// <summary>The level of a client in an app went down, or the client was blocked: its grants end with it (<paramref name="why"/> is <c>level</c> or <c>client</c>). The app is null for all apps.</summary>
    public static async ValueTask<int> EndForClientAsync(SqlTx tx, Guid clientId, Guid? appId, string why, DateTimeOffset now, CancellationToken ct) =>
        await tx.ExecAsync("update tool_chat_grants set ended_at = $4, ended_by = $3 where client_id = $1 and ($2::uuid is null or app_id = $2) and ended_at is null and expires_at > $4", ct, clientId, appId, why, now);

    /// <summary>The minute: a grant that ran out is marked ended (by "expired"), so the lists and the unique index agree.</summary>
    public static async ValueTask<int> SweepAsync(SqlTx tx, DateTimeOffset now, CancellationToken ct) =>
        await tx.ExecAsync("update tool_chat_grants set ended_at = expires_at, ended_by = 'expired' where ended_at is null and expires_at <= $1", ct, now);
}
