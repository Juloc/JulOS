using System.Text.RegularExpressions;
using Base.Data;
using Base.Web.Settings;

namespace JulOS.Tools;

/// <summary>
/// The press of a suggestion card of the AI app (decision 110, docs/TOOL-STATEMENTS.md section 10): the card id (used once per client, table <c>tool_cards</c>), how fresh the press must be and how many presses a person may have approved at once in an hour.
/// The rules are pure; the methods work inside the transaction of the proposal door and name the person of the row.
/// </summary>
public static partial class ToolCards
{
    [GeneratedRegex("^[A-Za-z0-9_-]{1,64}$")] private static partial Regex IdShape();

    /// <summary>A press is at most 60 seconds old; the AI app's clock may run a few seconds ahead of JulOS's (a press further ahead than that is "in the future").</summary>
    public static readonly TimeSpan MaxAge = TimeSpan.FromSeconds(60), MaxAhead = TimeSpan.FromSeconds(5);
    /// <summary>Card presses approved at once per person in the last hour; the next ones wait for the person's own approval.</summary>
    public const int MaxPerHour = 30;
    /// <summary>Rows older than this are removed (the freshness check alone makes an old id useless).</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromDays(2);

    /// <summary>
    /// The person's switch "confirm AI suggestion cards at once" (decision 111): the setting of the person (OPS-03), on when it was never set. Off: the press of a card is no yes, the request waits on /approvals like any other.
    /// </summary>
    public const string SettingKey = "tools.cards";

    public static SettingRule Rule => SettingRule.Bool(SettingKey, SettingScope.Person);

    /// <summary>Whether the person's cards are approved at once (decision 111): the row of the person, read in the caller's transaction; no row means on. Only an explicit false turns it off.</summary>
    public static async ValueTask<bool> EnabledForAsync(SqlTx tx, Guid userId, CancellationToken ct) =>
        (await tx.QueryAsync(EnabledSql, r => r.GetString(0), ct, userId, SettingKey)).FirstOrDefault() != "false";

    /// <summary>The same read for a service that only reads (it has no transaction); the answer is the stored JSON, <see cref="IsOn"/> says what it means.</summary>
    public const string EnabledSql = "select value::text from user_settings where user_id = $1 and key = $2";

    public static bool IsOn(string? stored) => stored != "false";

    public static bool IsId(string? s) => s is not null && IdShape().IsMatch(s);

    public static bool Fresh(DateTimeOffset confirmedAt, DateTimeOffset now) => confirmedAt <= now + MaxAhead && now - confirmedAt <= MaxAge;

    /// <summary>The same lock the proposal limits take, so two presses of one person at once cannot both pass the count.</summary>
    public static async ValueTask LockAsync(SqlTx tx, Guid userId, CancellationToken ct) => await tx.ExecAsync("select pg_advisory_xact_lock(hashtextextended($1::text, 0))", ct, userId);

    /// <summary>Takes the card id for this client, once: false when it was asked for before.</summary>
    public static async ValueTask<bool> TakeIdAsync(SqlTx tx, Guid clientId, string cardId, Guid userId, DateTimeOffset now, CancellationToken ct)
    {
        await tx.ExecAsync("delete from tool_cards where at < $1", ct, now - Keep);
        return await tx.ExecAsync("insert into tool_cards (client_id, card_id, user_id, at) values ($1, $2, $3, $4) on conflict do nothing", ct, clientId, cardId, userId, now) == 1;
    }

    /// <summary>Gives the id back (the press made no request because a limit refused it, so the same card may be tried again).</summary>
    public static async ValueTask ForgetAsync(SqlTx tx, Guid clientId, string cardId, CancellationToken ct) =>
        await tx.ExecAsync("delete from tool_cards where client_id = $1 and card_id = $2", ct, clientId, cardId);

    /// <summary>How many presses of the person were approved at once in the last hour.</summary>
    public static async ValueTask<long> ApprovedLastHourAsync(SqlTx tx, Guid userId, DateTimeOffset now, CancellationToken ct) =>
        (await tx.QueryAsync("select count(*) from tool_cards where user_id = $1 and immediate and at > $2", r => r.GetInt64(0), ct, userId, now - TimeSpan.FromHours(1))).First();

    public static async ValueTask MarkImmediateAsync(SqlTx tx, Guid clientId, string cardId, CancellationToken ct) =>
        await tx.ExecAsync("update tool_cards set immediate = true where client_id = $1 and card_id = $2", ct, clientId, cardId);
}
