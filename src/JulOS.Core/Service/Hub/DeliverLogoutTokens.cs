using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web.Notifications;

namespace JulOS.Hub;

/// <summary>
/// One round of the back-channel logout (OpenID Connect Back-Channel Logout 1.0; moved from the old <c>OidcLogoutService</c>). When a session of JulOS ends, every app that got a token for it receives a signed logout token at its registered address (and only there).
/// The way: every grant whose session is not valid any more is put into the queue (it does not matter how the session ended), every entry that is due is delivered (<see cref="LogoutDelivery"/>), a failure is tried again after 10 s, 1 min, 5 min and 30 min (five tries in
/// all), and the result stands in the security history. An entry that says "access ended" and is given up (or may not be sent) also becomes a notice to the owner of the centre. The apps are served at the same time, within one app one after another and only up to the first failure: a dead or slow app holds no other back. The entries are taken fairly across the apps (<see cref="IssuerFlow.DueLogoutsAsync"/>), and when an app was not reached the rest of its due entries wait as long as the failed one (<see cref="IssuerFlow.PushBackAppAsync"/>), so a dead app is not asked again and again with every entry it has. Now and then it cleans up.
/// System: the worker of the host calls it (<c>IssuerLogoutWorker</c>), no person and no address. Execute: it calls other servers and must not sit in a transaction or hold a connection (<see cref="Op.Execute"/>). Gives the number of deliveries tried.
/// </summary>
public sealed class DeliverLogoutTokens(IssuerFlow flow, IssuerKeys keys, IssuerCentre centre, LogoutDelivery delivery, AuditStore audit, Notifier notifier, TextCatalog texts, TimeProvider clock, Npgsql.NpgsqlDataSource db, ILogger<DeliverLogoutTokens> log) : Service<None, int>
{
    /// <summary>The wait after the n-th failed try; after that it is over.</summary>
    public static readonly TimeSpan[] Backoff = [TimeSpan.FromSeconds(10), TimeSpan.FromMinutes(1), TimeSpan.FromMinutes(5), TimeSpan.FromMinutes(30)];

    /// <summary>When issuer or key are missing only for a while (a wrong restart without the key file), it is tried again after this, without counting a try.</summary>
    public static readonly TimeSpan NotReadyWait = TimeSpan.FromMinutes(1);

    private DateTimeOffset _lastPurge = DateTimeOffset.MinValue;

    public override ServiceInfo Info => ServiceInfo.System(Op.Execute);

    protected override async ValueTask<Result<int>> Run(Call<None> c)
    {
        var now = clock.GetUtcNow();
        await flow.EnqueueForEndedSessionsAsync(now, c.Ct);
        var due = await flow.DueLogoutsAsync(now, 50, c.Ct);
        var issuer = (await centre.StateAsync(c.Ct)) is { Ready: true } state ? state.Issuer : null;
        await Task.WhenAll(due.GroupBy(j => j.AppId).Select(async group =>
        {
            // the logouts first: a settings event an app does not take (an app before it, decision 165) never holds back a sign-out
            foreach (var job in group.OrderBy(j => j.Settings))
            {
                var (reached, wait) = await DeliverAsync(job, issuer, c.Ct);
                if (reached || job.Settings) continue;
                await flow.PushBackAppAsync(job.AppId, job.Id, now, now + wait, c.Ct);
                break;
            }
        }));
        if (now - _lastPurge > TimeSpan.FromHours(1)) { _lastPurge = now; await flow.PurgeAsync(now, c.Ct); await keys.PurgeAsync(c.Ct); }
        return due.Count;
    }

    /// <summary>Delivers one entry. Not reached: the rest of the entries of the app wait for the given time (the wait of this entry, or when it was given up the first wait).</summary>
    private async Task<(bool Reached, TimeSpan Wait)> DeliverAsync(LogoutJob job, string? issuer, CancellationToken ct)
    {
        var now = clock.GetUtcNow();
        var (outcome, result) = await delivery.DeliverAsync(job, issuer, now, ct, job.Settings ? await PersonLook.OfSubAsync(db, job.Sub, ct) : null);
        switch (outcome)
        {
            case DeliveryOutcome.Delivered:
                await flow.FinishLogoutAsync(job.Id, result, now, ct);
                if (!job.Settings) await AuditAsync(job, "oidc.logout.ok", $"{job.AppName}: {job.UserName} ({job.Reason})");       // a changed setting is no event of the security history
                return (true, default);
            case DeliveryOutcome.Skipped:
                await flow.FinishLogoutAsync(job.Id, result, now, ct);
                if (result != "no_uri") await AuditAsync(job, job.Settings ? "oidc.settings.failed" : "oidc.logout.failed", $"{job.AppName}: {job.UserName} (address not allowed)");
                if (job.AccessEnded) await TellOwnerAsync(job, ct);
                return (true, default);
            case DeliveryOutcome.NotReady:
                log.LogWarning("OIDC: the logout token for {App} waits, the issuer or the signing key is missing.", job.AppName);
                await flow.DeferLogoutAsync(job.Id, now + NotReadyWait, result, ct);
                return (false, NotReadyWait);
            default:
                // refused: the app is there, so its other tokens go on; not reached: they wait
                var reached = outcome == DeliveryOutcome.Refused;
                if (job.Attempts < Backoff.Length)
                {
                    await flow.RetryLogoutAsync(job.Id, now + Backoff[job.Attempts], result, ct);
                    return (reached, Backoff[job.Attempts]);
                }
                // a token that keeps an app closed on a browser is never given up: it goes on at the last wait until the app takes it; it holds the others back no longer than a given-up one would
                if (job.Closes)
                {
                    await flow.RetryLogoutAsync(job.Id, now + Backoff[^1], result, ct);
                    if (job.Attempts == Backoff.Length) await AuditAsync(job, "oidc.logout.failed", $"{job.AppName}: {job.UserName}");
                    return (reached, Backoff[0]);
                }
                await flow.FinishLogoutAsync(job.Id, result, now, ct);
                await AuditAsync(job, job.Settings ? "oidc.settings.failed" : "oidc.logout.failed", $"{job.AppName}: {job.UserName}");
                if (job.AccessEnded) await TellOwnerAsync(job, ct);          // the app still takes the person's keys: somebody has to know
                return (reached, Backoff[0]);
        }
    }

    public const string NoticeKind = "access-ended";

    /// <summary>An entry that says "access ended" is given up: the owner of the centre gets a notice that names the app and the person, so they can block the person there.</summary>
    private async Task TellOwnerAsync(LogoutJob job, CancellationToken ct)
    {
        try
        {
            if (await flow.OwnerAsync(ct) is not { } owner) return;
            var set = texts.For(owner.Language);
            string Text(string key) => System.Text.Encoding.UTF8.GetString(set.Get(key));          // the values of a text set are HTML encoded, the notice takes plain text
            static string Plain(string s) => new([.. s.Where(c => !char.IsControl(c))]);
            var body = System.Net.WebUtility.HtmlDecode(Text("notice.access_ended.body")).Replace("{person}", Plain(job.UserName)).Replace("{app}", Plain(job.AppName));
            await notifier.SendAsync(owner.Id, new NotificationDraft(NoticeKind, System.Net.WebUtility.HtmlDecode(Text("notice.access_ended.title")),
                body.Length > NotificationRules.MaxBody ? body[..NotificationRules.MaxBody] : body, $"/centre/apps/{job.AppId:D}", "warn", job.AppId.ToString("N") + job.Sub.ToString("N")), ct);
        }
        catch (Exception e) when (e is not OperationCanceledException) { log.LogError(e, "The owner could not be told that {App} did not take the end of an access", job.AppName); }
    }

    private async Task AuditAsync(LogoutJob job, string evt, string detail)
    {
        try { await audit.AddAsync("oidc", evt, null, detail, CancellationToken.None); }
        catch (Exception e) { log.LogError(e, "The security history could not be written"); }
    }
}
