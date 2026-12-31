using Base.Accounts;
using Base.Core;
using Base.Service;
using JulOS.Hosts;
using JulOS.Hub;

namespace JulOS.Access;

/// <summary>
/// Where the signed-in person stands in front of an app they have no role in (the page "no access" shows a button, a waiting note or nothing from it). The app is named by its public client id; an unknown, blocked or closed app and a person who is in already answer the
/// same <see cref="AskState.Closed"/>, so nothing is learned of which app exists or how it is set (AUTH-08). Any signed-in person asks for themselves.
/// </summary>
[NoTool("the page of a refused sign-in is not a tool (TOOL-04)")]
public sealed class ReadAskState(TimeProvider clock) : Service<string?, AskState>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<AskState>> Run(Call<string?> c)
    {
        if (!IssuerRules.LooksLikeClientId(c.In)) return AskState.Closed;
        var facts = (await c.Sql.QueryAsync(AccessStore.AskSql, AccessStore.ReadAsk, c.Ct, c.In!, c.UserId)).FirstOrDefault();
        return facts is null ? AskState.Closed : AskRules.State(facts, clock.GetUtcNow());
    }
}

/// <summary>
/// A signed-in person with no role in an app asks to come in (decision 29, the same step as registering: <see cref="AppJoin"/>). In mode <c>approval</c> a request is made that waits for the owner (who is told by the notice of a new request); in mode <c>open</c> the person gets the
/// default role at once. Not asked: an app that is blocked or takes nobody by itself, a person who has a role already (the owner has one in every app) or is not active, a request that waits, one that was turned away less than 24 hours ago. At most six asks an hour and person.
/// The history gets <c>access.requested</c> or <c>access.registered</c>.
/// </summary>
[NoTool("asking to come into an app is for the page")]
public sealed class RequestAppAccess(AppJoin join, Hits hits, TimeProvider clock) : Service<string?, AskResult>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override async ValueTask<Result<AskResult>> Run(Call<string?> c)
    {
        if (!hits.Allow("app-ask:" + c.UserId, AskRules.PerHour, TimeSpan.FromHours(1))) return Error.TooMany(600);
        if (!IssuerRules.LooksLikeClientId(c.In)) return AskErrors.Closed;
        var facts = (await c.Tx.QueryAsync(AccessStore.AskSql, AccessStore.ReadAsk, c.Ct, c.In!, c.UserId)).FirstOrDefault();
        if (facts is null) return AskErrors.Closed;
        var name = (await c.Tx.QueryAsync("select name from users where id = $1 and state = 'active' and hub_ended_at is null", r => r.GetString(0), c.Ct, c.UserId)).FirstOrDefault();
        if (name is null) return AskErrors.Closed;
        switch (AskRules.State(facts, clock.GetUtcNow()))
        {
            case AskState.CanAsk: return await join.JoinAsync(c.Tx, c.UserId, name, facts.App, c.Ct);
            case AskState.Waiting: return AskErrors.Waiting;
            case AskState.Refused: return AskErrors.Refused;
            default: return AskErrors.Closed;
        }
    }
}

internal static class AskErrors
{
    /// <summary>One answer for an app that is unknown, blocked or closed to asking, a person who is in already and one who is not active.</summary>
    public static readonly Error Closed = Error.NotFound("access.ask_closed", "Asking for access is not possible here.");
    public static readonly Error Waiting = Error.Conflict("access.ask_waiting", "Your request is waiting.");
    public static readonly Error Refused = Error.Conflict("access.ask_refused", "Your last request was turned away. You may ask again after 24 hours.");
}
