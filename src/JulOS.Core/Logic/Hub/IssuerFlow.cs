using Base.Accounts;
using Base.Data;
using Npgsql;

namespace JulOS.Hub;

/// <summary>
/// The flow of the sign-in centre in the database (moved from the old <c>OidcFlowStore</c>): codes (single use, only as a hash), access tokens, the link "this session of JulOS gave that app a token" (grants) and the queue of the logout tokens.
/// Times come from the caller (a <see cref="TimeProvider"/>), not from the database, so tests can steer them. The store owns its connections, like the base's stores do.
/// </summary>
public sealed class IssuerFlow(NpgsqlDataSource db)
{
    /// <summary>A used code stays in the table this long, so that its reuse is noticed.</summary>
    public static readonly TimeSpan CodeKeep = TimeSpan.FromHours(1);

    /// <summary>
    /// The condition of a valid session of the base (the same as <c>SessionStore.Valid</c>, which is internal to the base: idle time, longest life, the person is active and has finished their set-up), with <c>s</c> the session and <c>u</c> the person.
    /// A test (<c>IssuerSessionRuleTests</c>) keeps it equal to what the base accepts.
    /// </summary>
    internal static readonly string Valid = $"s.created_at > now() - interval '{SessionStore.MaxDays} days' and s.last_seen > now() - interval '{SessionStore.IdleDays} days' and u.state = 'active' and u.hub_ended_at is null and (u.totp_confirmed or u.hub_sub is not null) and s.parked is null";

    // ---- codes ----

    /// <summary>
    /// Stores a code, only while its session is valid: the row of the session is held for it, so a switch of the account at the same moment waits and then takes the code with it, or comes first and no code is made (false).
    /// </summary>
    public async Task<bool> IssueCodeAsync(string codeHash, Guid appId, Guid userId, Guid sessionId, string redirectUri, string challenge, string? nonce, string scope, DateTimeOffset authTime, DateTimeOffset expires, CancellationToken ct = default, string? browser = null) =>
        await db.ExecAsync($@"insert into oidc_codes (hash, app_id, user_id, session_id, redirect_uri, code_challenge, nonce, scope, auth_time, expires_at, browser)
            select $1, $2::uuid, $3::uuid, s.id, $5, $6, $7::text, $8, $9::timestamptz, $10::timestamptz, $11::text from sessions s join users u on u.id = s.user_id where s.id = $4 and {Valid} for share of s", ct,
            codeHash, appId, userId, sessionId, redirectUri, challenge, nonce, scope, authTime, expires, browser) == 1;

    /// <summary>
    /// Holds the valid session for the caller's transaction, which is about to give an app a grant of it: a switch of the account waits until the grant is there and then ends it. False: the session is over or left its browser.
    /// </summary>
    public static async ValueTask<bool> HoldSessionAsync(SqlTx tx, Guid sessionId, CancellationToken ct = default) =>
        (await tx.QueryAsync($"select 1 from sessions s join users u on u.id = s.user_id where s.id = $1 and {Valid} for share of s", r => r.GetInt32(0), ct, sessionId)).Count == 1;

    /// <summary>
    /// Redeems a code inside the caller's transaction (SVC-01: the caller opens it, this never does): exactly once (atomic), only for the app it belongs to, and only before it expires. Afterwards it is used up even when the caller still refuses the address or PKCE (a guessed code cannot be tried again and again):
    /// the caller commits <paramref name="tx"/> for that. Redeeming, the grant and the access token happen in ONE transaction: a second, simultaneous presentation of the same code waits until the first is done and then truly revokes everything that came of it.
    /// A transaction that is disposed without a commit (an error while signing, for example) leaves the code valid. Gives null when there is no fresh code of this app.
    /// </summary>
    public static async ValueTask<AuthorizationCode?> BeginRedeemAsync(SqlTx tx, string codeHash, Guid appId, DateTimeOffset now, CancellationToken ct = default)
    {
        var rows = await tx.QueryAsync("update oidc_codes set used_at = $3 where hash = $1 and app_id = $2 and used_at is null and expires_at > $3 returning user_id, session_id, redirect_uri, code_challenge, nonce, scope, auth_time, browser",
            r => new AuthorizationCode(r.GetGuid(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.TextOrNull(4), r.GetString(5), r.Time(6), r.TextOrNull(7)), ct, codeHash, appId, now);
        return rows.Count == 0 ? null : rows[0];
    }

    /// <summary>Notes that this session gave the app a token, in the redeeming transaction. Gives the "sid" (the same for a session and an app; not the value of the cookie).</summary>
    public static async ValueTask<string> UpsertGrantAsync(SqlTx tx, Guid sessionId, Guid appId, Guid userId, Guid sub, string userName, DateTimeOffset now, CancellationToken ct = default, string? browser = null) =>
        (await tx.QueryAsync("insert into oidc_grants (session_id, app_id, user_id, sub, user_name, sid, issued_at, browser) values ($1, $2, $3, $4, $5, $6, $7, $8) on conflict (session_id, app_id) do update set issued_at = excluded.issued_at, browser = coalesce(excluded.browser, oidc_grants.browser) returning sid",
            r => r.GetString(0), ct, sessionId, appId, userId, sub, userName, IssuerRules.NewSid(), now, browser))[0];

    public static ValueTask<int> AddAccessTokenAsync(SqlTx tx, string tokenHash, Guid appId, Guid userId, Guid sessionId, string codeHash, string scope, DateTimeOffset expires, CancellationToken ct = default) =>
        tx.ExecAsync("insert into oidc_tokens (hash, app_id, user_id, session_id, code_hash, scope, expires_at) values ($1, $2, $3, $4, $5, $6, $7)", ct, tokenHash, appId, userId, sessionId, codeHash, scope, expires);

    // ---- refresh tokens (standard clients, scope offline_access) ----

    /// <summary>A refresh token lives this long from its issue; every use gives a new one for as long again. It never outlives its session (see <see cref="EnqueueForEndedSessionsAsync"/>).</summary>
    public static readonly TimeSpan RefreshLifetime = TimeSpan.FromDays(30);

    /// <summary>What the access tokens of a family are filed under in <c>oidc_tokens.code_hash</c> (the column that the exchange fills with the hash of the code), so a revocation reaches them.</summary>
    public static string FamilyKey(Guid family) => "rf:" + family.ToString("N");

    /// <summary>Makes a refresh token of a family in the caller's transaction; only its hash is stored. Gives the token in the clear.</summary>
    public static async ValueTask<string> AddRefreshAsync(SqlTx tx, Guid family, Guid appId, Guid userId, Guid sessionId, string scope, DateTimeOffset authTime, DateTimeOffset now, CancellationToken ct = default)
    {
        var token = IssuerRules.NewCode();
        await tx.ExecAsync("insert into oidc_refresh (hash, family, app_id, user_id, session_id, scope, auth_time, created_at, expires_at) values ($1, $2, $3, $4, $5, $6, $7, $8, $9)", ct,
            IssuerRules.Hash(token), family, appId, userId, sessionId, scope, authTime, now, now + RefreshLifetime);
        return token;
    }

    public Task<RefreshRow?> FindRefreshAsync(string tokenHash, Guid appId, CancellationToken ct = default) =>
        db.FirstAsync("select family, user_id, session_id, scope, auth_time, expires_at, used_at from oidc_refresh where hash = $1 and app_id = $2",
            r => new RefreshRow(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetString(3), r.Time(4), r.Time(5), r.IsDBNull(6) ? null : r.Time(6)), ct, tokenHash, appId);

    /// <summary>Uses the token up in the caller's transaction (exactly once, atomically): gives false when it was used already or is gone.</summary>
    public static async ValueTask<bool> UseRefreshAsync(SqlTx tx, string tokenHash, DateTimeOffset now, CancellationToken ct = default) =>
        await tx.ExecAsync("update oidc_refresh set used_at = $2 where hash = $1 and used_at is null and expires_at > $2", ct, tokenHash, now) == 1;

    /// <summary>A whole family ends (reuse of a dead token, or the person lost the right): the tokens and the access tokens that came of it go. With <paramref name="logout"/> the session also ends at the app (the logout token is queued), as for a reused code.</summary>
    public async Task RevokeFamilyAsync(Guid family, Guid appId, Guid sessionId, bool logout, DateTimeOffset now, CancellationToken ct = default)
    {
        // every access token the app got for this session goes (the first one from the exchange of the code too), and the family; both rows belong to the app (DATA-01)
        await db.ExecAsync("delete from oidc_tokens where app_id = $1 and session_id = $2", ct, appId, sessionId);
        await db.ExecAsync("delete from oidc_refresh where family = $1 and app_id = $2", ct, family, appId);
        if (logout) await EnqueueLogoutsAsync(appId, sessionId, userId: null, "refresh_reused", now, ct);
    }

    /// <summary>
    /// The code was used before (reuse, RFC 6749 4.1.2): what came of it is revoked (access tokens deleted, the session of the app ended through its logout token). Gives true when it was a used code of this app.
    /// </summary>
    public async Task<bool> RevokeReusedCodeAsync(string codeHash, Guid appId, DateTimeOffset now, CancellationToken ct = default)
    {
        if (await db.ScalarAsync<Guid?>("select session_id from oidc_codes where hash = $1 and app_id = $2 and used_at is not null", ct, codeHash, appId) is not { } session) return false;
        await db.ExecAsync("delete from oidc_tokens where code_hash = $1 and app_id = $2", ct, codeHash, appId);
        await EnqueueLogoutsAsync(appId, session, userId: null, "code_reused", now, ct);
        return true;
    }

    // ---- the session ----

    /// <summary>
    /// The session of JulOS when it is valid: who, the <c>sub</c> the apps know them by (made now for a person who has none yet), and when they last proved who they are (<c>auth_time</c>: the later of the start of the session and the last
    /// confirmation, AUTH-15), and how the session began.
    /// </summary>
    public async Task<IssuerSession?> SessionAsync(Guid sessionId, CancellationToken ct = default)
    {
        var row = await db.FirstAsync($"select u.id, u.name, p.sub, greatest(s.created_at, coalesce(s.confirmed_at, s.created_at)), s.strength from sessions s join users u on u.id = s.user_id left join person_sub p on p.user_id = u.id where s.id = $1 and {Valid}",
            r => new SessionRow(r.GetGuid(0), r.GetString(1), r.IsDBNull(2) ? null : r.GetGuid(2), r.Time(3), r.GetString(4)), ct, sessionId);
        if (row is null) return null;
        return new IssuerSession(row.UserId, row.UserName, row.Sub ?? await SubOfAsync(row.UserId, ct), row.AuthTime, row.Strength);
    }

    private sealed record SessionRow(Guid UserId, string UserName, Guid? Sub, DateTimeOffset AuthTime, string Strength);

    /// <summary>The <c>sub</c> of a person; made once, stays for their life (a person of the old JulOS keeps the one they had, the import wrote it).</summary>
    public async Task<Guid> SubOfAsync(Guid userId, CancellationToken ct = default) =>
        (await db.ScalarAsync<Guid?>("insert into person_sub (user_id) values ($1) on conflict (user_id) do update set user_id = excluded.user_id returning sub", ct, userId))!.Value;

    /// <summary>The "sid" this session of JulOS gave the app (null: no token issued there yet, or the grant is over).</summary>
    public Task<string?> GrantSidAsync(Guid sessionId, Guid appId, CancellationToken ct = default) =>
        db.ScalarAsync<string>("select sid from oidc_grants where session_id = $1 and app_id = $2", ct, sessionId, appId);

    // ---- grants and access tokens ----

    public Task<IssuerAccessToken?> FindAccessTokenAsync(string tokenHash, DateTimeOffset now, CancellationToken ct = default) =>
        db.FirstAsync("select app_id, user_id, session_id, scope from oidc_tokens where hash = $1 and expires_at > $2", r => new IssuerAccessToken(r.GetGuid(0), r.GetGuid(1), r.GetGuid(2), r.GetString(3)), ct, tokenHash, now);

    public async Task<IReadOnlyDictionary<Guid, int>> GrantCountsAsync(CancellationToken ct = default) =>
        (await db.QueryAsync("select app_id, count(*)::int from oidc_grants group by app_id", r => (r.GetGuid(0), r.GetInt32(1)), ct)).ToDictionary(x => x.Item1, x => x.Item2);

    // ---- the queue of the logout tokens ----

    /// <summary>
    /// Every grant whose session of JulOS is not valid any more (signed out, device removed, expired, person deleted or blocked, password changed) goes into the queue. So it does not matter by which way a session ends: there is no way that could forget the
    /// logout token. Gives the count.
    /// </summary>
    public Task<int> EnqueueForEndedSessionsAsync(DateTimeOffset now, CancellationToken ct = default) =>
        db.ExecAsync($@"with ended as (
              delete from oidc_grants g
              where not exists (select 1 from sessions s join users u on u.id = s.user_id where s.id = g.session_id and {Valid})
              returning g.app_id, g.sub, g.user_name, g.sid, g.session_id, g.browser),
            gone as (delete from oidc_refresh f where not exists (select 1 from sessions s join users u on u.id = s.user_id where s.id = f.session_id and {Valid}))
            insert into oidc_logouts (app_id, sub, user_name, sid, reason, created_at, next_at, browser)
              select e.app_id, e.sub, e.user_name, e.sid, 'session_ended', $1, $1, coalesce((select s.parked from sessions s where s.id = e.session_id), e.browser) from ended e", ct, now);

    // ---- several accounts on one browser (the base's decision 1156) ----

    /// <summary>A grant this young may still be on its way into the app (the app makes its session after it got the tokens), so it is told a second time.</summary>
    public static readonly TimeSpan FreshGrant = TimeSpan.FromSeconds(30);

    /// <summary>When the second token of a young grant is due.</summary>
    public static readonly TimeSpan SecondTell = TimeSpan.FromSeconds(20);

    /// <summary>
    /// The account of this session left the browser: its grants go into the queue (with the mark of the browser, so the apps stay closed there until they took the token), its codes, access tokens and refresh tokens go. The session stays.
    /// Gives the number of apps to tell.
    /// </summary>
    public Task<int> LeaveAsync(Guid sessionId, string browser, DateTimeOffset now, CancellationToken ct = default) =>
        db.InTransactionAsync(async (conn, tx) =>
        {
            await conn.ExecAsync(tx, "delete from oidc_codes where session_id = $1", ct, sessionId);
            await conn.ExecAsync(tx, "delete from oidc_tokens where session_id = $1", ct, sessionId);
            await conn.ExecAsync(tx, "delete from oidc_refresh where session_id = $1", ct, sessionId);
            await conn.ExecAsync(tx, @"insert into oidc_logouts (app_id, sub, user_name, sid, reason, created_at, next_at, browser)
                select app_id, sub, user_name, sid, 'account_switched', $2, $3, $5::text from oidc_grants where session_id = $1 and issued_at > $4", ct, sessionId, now, now + SecondTell, now - FreshGrant, browser);
            return await conn.ExecAsync(tx, @"with moved as (delete from oidc_grants where session_id = $1 returning app_id, sub, user_name, sid)
                insert into oidc_logouts (app_id, sub, user_name, sid, reason, created_at, next_at, browser) select app_id, sub, user_name, sid, 'account_switched', $3, $3, $2::text from moved", ct, sessionId, browser, now);
        }, ct);

    /// <summary>The statement of <see cref="ClosedAppsAsync"/>; the desk reads it on the request's own connection.</summary>
    public const string ClosedSql = "select distinct app_id from oidc_logouts where browser = $1 and (done_at is null or result <> 'ok') and sub is distinct from (select sub from person_sub where user_id = $2)";

    /// <summary>The apps this browser keeps closed for this person: they have not taken the logout token of ANOTHER person who was signed in here (on the way, given up, or the app has no address for it).</summary>
    public async Task<IReadOnlyList<Guid>> ClosedAppsAsync(string browser, Guid userId, CancellationToken ct = default) =>
        await db.QueryAsync(ClosedSql, r => r.GetGuid(0), ct, browser, userId);

    /// <summary>The app signed in anew on this browser, so its session there is this person's: what was owed for somebody else keeps it closed no longer. The tokens are still delivered.</summary>
    public Task OpenAgainAsync(string browser, Guid appId, Guid sub, CancellationToken ct = default) =>
        db.ExecAsync("update oidc_logouts set browser = null where browser = $1 and app_id = $2 and sub <> $3", ct, browser, appId, sub);

    /// <summary>Ends the sessions of an app (it was blocked, or a person lost their role): the grants go into the queue. <paramref name="userId"/> null: all people; <paramref name="sessionId"/> null: all sessions.</summary>
    /// <summary>The statement behind <see cref="EnqueueLogoutsAsync(Guid, Guid?, Guid?, string, DateTimeOffset, CancellationToken)"/>; the administration runs it inside its own transaction (<see cref="AppRegistry"/>), with the same parameters.</summary>
    public const string EnqueueSql = @"with moved as (
              delete from oidc_grants where app_id = $1 and ($2::uuid is null or session_id = $2) and ($3::uuid is null or user_id = $3)
              returning app_id, sub, user_name, sid, browser),
            gone as (delete from oidc_refresh where app_id = $1 and ($2::uuid is null or session_id = $2) and ($3::uuid is null or user_id = $3))
            insert into oidc_logouts (app_id, sub, user_name, sid, reason, created_at, next_at, browser) select app_id, sub, user_name, sid, $4, $5, $5, browser from moved";

    // ---- access ended (the role taken, the person blocked or deleted) ----

    /// <summary>
    /// One entry per app and person that says the access ENDED (no session: <c>sid</c> empty), for every app of the family with an address for logout tokens ($1 null) or one ($1), also where the person has no grant: they may hold keys without a session.
    /// A person without a <c>sub</c> never signed in to any app, so no app knows them. An entry that still waits is not made twice.
    /// </summary>
    private const string AccessEndedInsert = @"insert into oidc_logouts (app_id, sub, user_name, sid, reason, created_at, next_at, access_ended)
            select a.id, p.sub, u.name, '', $3, $4::timestamptz, $4::timestamptz, true from oidc_apps a cross join users u join person_sub p on p.user_id = u.id
            where u.id = $2 and ($1::uuid is null or a.id = $1) and a.kind = 'base' and a.backchannel_uri is not null          -- a foreign app knows no such claim
              and not exists (select 1 from oidc_logouts o where o.app_id = a.id and o.sub = p.sub and o.access_ended and o.done_at is null)";

    /// <summary>The person is blocked or deleted: every app is told, whatever roles the person held.</summary>
    public const string AccessOverSql = AccessEndedInsert;

    /// <summary>A role went: the app is told only when the person may not use it now (no role the app offers, and not the owner of the centre).</summary>
    public static readonly string AccessLostSql = AccessEndedInsert + $@"
              and u.id is distinct from ({IssuerOwner.IdSql})
              and not exists (select 1 from oidc_roles r where r.app_id = a.id and r.user_id = u.id and r.role = any(a.roles))";

    public Task<int> EnqueueLogoutsAsync(Guid appId, Guid? sessionId, Guid? userId, string reason, DateTimeOffset now, CancellationToken ct = default) =>
        db.ExecAsync(EnqueueSql, ct, appId, sessionId, userId, reason, now);

    public Task<int> EnqueueLogoutsAsync(Guid appId, Guid? userId, string reason, DateTimeOffset now, CancellationToken ct = default) => EnqueueLogoutsAsync(appId, null, userId, reason, now, ct);

    /// <summary>
    /// The entries that are due, at most <paramref name="limit"/>, taken FAIRLY: the oldest entry of every app first, then the second of every app, and so on (<c>row_number</c> over the app). An app with many due entries (a dead one) cannot fill the window and keep the entries of
    /// the other apps out of it; one app alone still gets the whole window. Within an app the entries stay in the order of their ids.
    /// </summary>
    public Task<List<LogoutJob>> DueLogoutsAsync(DateTimeOffset now, int limit, CancellationToken ct = default) =>
        db.QueryAsync(@"select l.id, l.app_id, a.name, a.client_id, a.backchannel_uri, l.sub, l.user_name, l.sid, l.reason, l.attempts, a.backchannel_private, a.id_token_signed_response_alg, l.browser is not null, l.access_ended
            from (select d.*, row_number() over (partition by d.app_id order by d.id) as turn from oidc_logouts d where d.done_at is null and d.next_at <= $1) l
            join oidc_apps a on a.id = l.app_id order by l.turn, l.id limit $2",
            r => new LogoutJob(r.GetInt64(0), r.GetGuid(1), r.GetString(2), r.GetString(3), r.TextOrNull(4), r.GetGuid(5), r.GetString(6), r.GetString(7), r.GetString(8), r.GetInt32(9), r.GetBoolean(10), r.GetString(11), r.GetBoolean(12), r.GetBoolean(13)), ct, now, limit);

    /// <summary>
    /// After an app was not reached: the other entries of that app that are due now wait until <paramref name="next"/> too, without counting a try (the failed entry has its own wait and count). So a dead app is tried once per wait and holds nothing else back. Gives how many moved.
    /// </summary>
    public Task<int> PushBackAppAsync(Guid appId, long exceptId, DateTimeOffset now, DateTimeOffset next, CancellationToken ct = default) =>
        db.ExecAsync("update oidc_logouts set next_at = $4 where app_id = $1 and id <> $2 and done_at is null and next_at <= $3", ct, appId, exceptId, now, next);

    public Task FinishLogoutAsync(long id, string result, DateTimeOffset now, CancellationToken ct = default) =>
        db.ExecAsync("update oidc_logouts set done_at = $2, result = $3, attempts = attempts + 1 where id = $1", ct, id, now, result);

    public Task RetryLogoutAsync(long id, DateTimeOffset next, string result, CancellationToken ct = default) =>
        db.ExecAsync("update oidc_logouts set next_at = $2, result = $3, attempts = attempts + 1 where id = $1", ct, id, next, result);

    /// <summary>Moves an entry without counting an attempt (delivery was not possible at all: the issuer or the key is missing).</summary>
    public Task DeferLogoutAsync(long id, DateTimeOffset next, string result, CancellationToken ct = default) =>
        db.ExecAsync("update oidc_logouts set next_at = $2, result = $3 where id = $1", ct, id, next, result);

    /// <summary>The owner of the centre and their language, for a notice of the queue; null when there is no owner.</summary>
    public Task<OwnerLang?> OwnerAsync(CancellationToken ct = default) =>
        db.FirstAsync($"select u.id, (select value #>> '{{}}' from user_settings s where s.user_id = u.id and s.key = 'lang') from users u where u.id = ({IssuerOwner.IdSql})", r => new OwnerLang(r.GetGuid(0), r.TextOrNull(1)), ct);

    /// <summary>Cleans up: expired codes and tokens, finished logouts after a week.</summary>
    public async Task PurgeAsync(DateTimeOffset now, CancellationToken ct = default)
    {
        await db.ExecAsync("delete from oidc_codes where expires_at < $1", ct, now - CodeKeep);
        await db.ExecAsync("delete from oidc_tokens where expires_at < $1", ct, now);
        // one that still keeps an app closed on a browser stays as long as a session can
        await db.ExecAsync("delete from oidc_logouts where done_at is not null and done_at < $1 and (browser is null or result = 'ok' or done_at < $2)", ct, now - TimeSpan.FromDays(7), now - TimeSpan.FromDays(SessionStore.MaxDays));
    }
}
