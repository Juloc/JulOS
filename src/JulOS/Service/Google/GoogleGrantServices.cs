using Base.Accounts;
using Base.Core;
using Base.Service;
using JulOS.Hosts;

namespace JulOS.Google;

/// <summary>
/// Asks every linked app with the right google whether it holds a Google connection for the CALLER (decision 146). The person is the caller and nobody else: there is no input, so nobody can ask about another. It changes nothing
/// (<c>status</c>). An Execute service: it calls other servers, side by side, each with its own limit, inside no transaction. Every signed-in person may run it for themselves; the answer names an app only when it holds a connection for
/// them or they have a role in it (<see cref="GoogleGrant.MineAsync"/>), so nobody learns here which other apps the house has. One visit calls every app, so a person has <see cref="PerMinute"/> rounds a minute.
/// </summary>
[NoTool("about the Google access of a person: a person's own step on a page, never an AI's (TOOL-04)")]
public sealed class AskGoogleGrant(GoogleGrant grant, Hits hits) : Service<None, GoogleRound>
{
    /// <summary>The rounds (visits and presses together) one person may start in a minute.</summary>
    public const int PerMinute = 10;

    internal static bool Allowed(Hits hits, Guid user) => hits.Allow("google-grant:" + user.ToString("N"), PerMinute, TimeSpan.FromMinutes(1));

    // not ReadsOnly: the first order ever for an algorithm makes the centre's signing key (IssuerKeys.ActiveAsync), a write; it changes nothing of the person
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<GoogleRound>> Run(Call<None> c) =>
        Allowed(hits, c.UserId) ? await grant.MineAsync(c.UserId, await grant.RoundAsync(c.UserId, GoogleGrantCaller.Status, c.Ct), c.Ct) : HostErrors.TooManyCodes;
}

/// <summary>
/// Ends the whole Google access of the CALLER (decision 146): <c>revoke</c> to every linked app with the right google; the answer is the result per app. A dangerous step (AUTH-15: the button of the page that names the apps is the one
/// confirmation). One line of the history with each app's result and nothing else.
/// </summary>
[NoTool("ends a person's access at Google: a person's own press, never an AI's (TOOL-04); a step-up guards it.")]
public sealed class EndGoogleGrant(GoogleGrant grant, AuditStore audit, Hits hits) : Service<None, GoogleRound>
{
    public const string Purpose = "google.end", Event = "google.ended";

    public override ServiceInfo Info => new(Op.Execute, Permissions.Session) { StepUp = Purpose };

    protected override async ValueTask<Result<GoogleRound>> Run(Call<None> c)
    {
        if (!AskGoogleGrant.Allowed(hits, c.UserId)) return HostErrors.TooManyCodes;
        var round = await grant.RoundAsync(c.UserId, GoogleGrantCaller.Revoke, c.Ct);
        await audit.AddAsync(c.Caller.Name, Event, c.Client.Address, Said(round), CancellationToken.None);
        return await grant.MineAsync(c.UserId, round, c.Ct);
    }

    /// <summary>The results as the history line says them: each app's address and what came of it, never anything about the person.</summary>
    public static string Said(GoogleRound round) =>
        round.Apps.Count == 0 ? "no linked app" : string.Join(", ", round.Apps.Select(a => a.Origin + "=" + (a.Yes switch { true => "revoked", false => "nothing or pending", _ => "not reached" })));
}

/// <summary>One round of the queue of revokes that did not arrive, and the sweep of old registered starts (decision 146): the worker's, run every minute. It calls other servers, inside no transaction.</summary>
[NoTool("background work of JulOS, never a tool (TOOL-04)")]
public sealed class RetryGoogleRevokes(GoogleGrant grant) : Service<None, None>
{
    public override ServiceInfo Info => ServiceInfo.System(Op.Execute);

    protected override async ValueTask<Result<None>> Run(Call<None> c)
    {
        await grant.RetryAsync(c.Ct);
        return new None();
    }
}
