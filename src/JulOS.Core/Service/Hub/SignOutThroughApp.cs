using Base.Accounts;
using Base.Core;
using Base.Service;

namespace JulOS.Hub;

/// <summary>
/// Ends the session of JulOS at the request of an app (RP-initiated logout). The same end as the sign-out of the base (the session row goes, so the apps hear of it through their logout tokens: the worker queues every grant whose session is gone, however it ended),
/// and a line in the history that says an app asked for it. The page clears the cookie. Execute: see <see cref="ReadDiscovery"/>.
/// </summary>
[NoTool("the sign-in centre is not a tool (TOOL-04)")]
public sealed class SignOutThroughApp(AccountService accounts, KeptSessions kept, AuditStore audit, ILogger<SignOutThroughApp> log) : Service<string?, None>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<None>> Run(Call<string?> c)
    {
        // the account leaves this browser (several accounts): its apps are told now and stay closed here until they took the token; the other accounts stay
        if (c.Client.Device is { } browser) await kept.SigningOutAsync(c.Caller.SessionId, c.UserId, browser, c.Ct);
        await accounts.LogoutSessionAsync(c.UserId, c.Caller.Name, c.Caller.SessionId, c.Client.Address, c.Ct);
        try { await audit.AddAsync(c.Caller.Name, "oidc.signout", c.Client.Address, c.In, CancellationToken.None); }
        catch (Exception e) { log.LogError(e, "The security history could not be written"); }
        return new None();
    }
}
