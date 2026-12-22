using Base.Data;
using JulOS.Hub;
using JulOS.Links;
using Npgsql;

namespace JulOS.Google;

/// <summary>
/// The end of the Google grant of ONE person (decision 146): JulOS holds no Google token, so it asks the linked apps with the right <c>google</c>, all side by side, each bounded by the caller. The statements are its own (the calls are
/// to other servers and sit inside no transaction, SVC-01): the person's id at the apps (their own row), JulOS's address and the list of the apps.
/// </summary>
public sealed class GoogleGrant(NpgsqlDataSource db, GoogleGrantCaller caller, TimeProvider clock)
{
    /// <summary>How long a revoke of a deleted person is tried again before it is dropped, and when it is tried first.</summary>
    public static readonly TimeSpan GiveUp = TimeSpan.FromHours(24), FirstRetry = TimeSpan.FromMinutes(1);

    /// <summary>The person's id at the apps, or null when they never had one.</summary>
    public async Task<Guid?> SubAsync(Guid userId, CancellationToken ct) => await db.ScalarAsync<Guid?>(GoogleStore.SubOfPerson, ct, userId);

    public async Task<IReadOnlyList<GoogleTarget>> TargetsAsync(CancellationToken ct) => await db.QueryAsync(GoogleStore.Targets, GoogleStore.ReadTarget, ct, LinkRules.Google);

    public async Task<string?> IssuerAsync(CancellationToken ct) =>
        IssuerRules.CheckIssuer(await db.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = $1", ct, IssuerSettings.Key)).Issuer;

    /// <summary>Sends <paramref name="action"/> for this <paramref name="sub"/> to every one of these apps at once and gives each its answer, in the order given.</summary>
    public async Task<IReadOnlyList<bool?>> SendAsync(IReadOnlyList<GoogleTarget> apps, Guid sub, string action, CancellationToken ct)
    {
        var issuer = await IssuerAsync(ct);
        return await Task.WhenAll(apps.Select(a => caller.AskAsync(a, issuer, sub, action, ct)));
    }

    /// <summary>The round of one person: the apps and what each answered. A person with no id at the apps has nothing anywhere, and nothing is sent.</summary>
    public async Task<GoogleRound> RoundAsync(Guid userId, string action, CancellationToken ct)
    {
        var apps = await TargetsAsync(ct);
        IReadOnlyList<bool?> answers = await SubAsync(userId, ct) is { } sub ? await SendAsync(apps, sub, action, ct) : [.. apps.Select(_ => (bool?)false)];
        return new GoogleRound([.. apps.Select((a, i) => new GoogleReply(a.Name, a.Origin, answers[i], a.ClientId is not null))]);
    }

    /// <summary>
    /// The round as this person may see it: the owner of the centre sees every app; anybody else an app that holds a connection for them, or one they have a role in (their own rows). An app that did not answer and
    /// is not theirs may still hold their access, so it is said that there is one, without its name. The order itself always goes to every app with the right.
    /// </summary>
    public async Task<GoogleRound> MineAsync(Guid userId, GoogleRound round, CancellationToken ct)
    {
        if (await db.ScalarAsync<bool>(JulOS.Store.StoreErrors.IsOwnerSql, ct, userId)) return round;
        var mine = (await db.QueryAsync(GoogleStore.OriginsOfPerson, r => r.GetString(0), ct, userId)).ToHashSet(StringComparer.Ordinal);
        bool Named(GoogleReply a) => a.Yes == true || mine.Contains(a.Origin);
        return new GoogleRound([.. round.Apps.Where(Named)], Unnamed: round.Apps.Any(a => a.Yes is null && a.Asked && !Named(a)));
    }

    /// <summary>
    /// A person is being deleted and still is there: <c>revoke</c> to every linked app with the right, all at once. An app that did not take it is queued (only the person's id at the apps and the link) for <see cref="GiveUp"/>. Gives the apps
    /// and their answers. An app without a sign-in client cannot hold a connection under this id and cannot be asked, so it is not queued.
    /// </summary>
    public async Task<GoogleRound> RevokeForDeletionAsync(Guid userId, CancellationToken ct)
    {
        if (await SubAsync(userId, ct) is not { } sub) return new GoogleRound([]);
        var apps = await TargetsAsync(ct);
        var answers = await SendAsync(apps, sub, GoogleGrantCaller.Revoke, ct);
        var now = clock.GetUtcNow();
        for (var i = 0; i < apps.Count; i++)
            if (answers[i] is null && apps[i].ClientId is not null) await db.ExecAsync(GoogleStore.QueueRevoke, ct, apps[i].LinkId, sub, now, now + FirstRetry);
        return new GoogleRound([.. apps.Select((a, i) => new GoogleReply(a.Name, a.Origin, answers[i], a.ClientId is not null))]);
    }

    /// <summary>
    /// One round of the queue: rows older than <see cref="GiveUp"/> go, the due ones are sent again; an answer of any kind ends the row (the app took the order over), as does a link that is gone or has lost the right.
    /// Old registered starts are swept in the same round.
    /// </summary>
    public async Task RetryAsync(CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        await db.ExecAsync(GoogleStore.SweepExpiredReturns, ct, now);
        await db.ExecAsync(GoogleStore.DropOldRevokes, ct, now - GiveUp);
        var due = await db.QueryAsync(GoogleStore.ClaimRevokes, r => (Link: r.GetGuid(0), Sub: r.GetGuid(1)), ct, now);
        if (due.Count == 0) return;
        var apps = (await TargetsAsync(ct)).ToDictionary(a => a.LinkId);
        var issuer = await IssuerAsync(ct);
        await Task.WhenAll(due.Select(async row =>
        {
            if (!apps.TryGetValue(row.Link, out var app) || await caller.AskAsync(app, issuer, row.Sub, GoogleGrantCaller.Revoke, ct) is not null)
                await db.ExecAsync(GoogleStore.DropRevoke, ct, row.Link, row.Sub);
        }));
    }
}
