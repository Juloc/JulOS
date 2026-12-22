using Base.Data;
using JulOS.Hub;
using JulOS.Links;
using Npgsql;

namespace JulOS.Google;

/// <summary>
/// The end of the Google grant of ONE person (decision 146): JulOS holds no Google token, so it asks the linked apps with the right <c>google</c>, all side by side, each bounded by the caller. The statements are its own (the calls are
/// to other servers and sit inside no transaction, SVC-01): the person's id at the apps (their own row), JulOS's address and the list of the apps.
/// </summary>
public sealed class GoogleGrant(NpgsqlDataSource db, GoogleGrantCaller caller)
{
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
        return new GoogleRound([.. apps.Select((a, i) => new GoogleReply(a.Name, a.Origin, answers[i]))]);
    }
}
