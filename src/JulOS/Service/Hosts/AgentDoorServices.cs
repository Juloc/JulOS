using Base.Core;
using Base.Service;
using JulOS.Hub;
using JulOS.Tools;

namespace JulOS.Hosts;

// The services behind the agent's doors (docs/HOSTS.md) and the door for apps (docs/HOSTS-DOOR.md). The proof of the agent is the code or the token, compared by its hash INSIDE the service; the own door under /api/agent-link only keeps the guard from asking an agent for a session.

/// <summary>The refusals of the agent's doors. Their messages are read by the installer and the agent, not by a browser, and there is no language of the person at these doors: they are English like every other answer of the same doors (I18N-02: the code is stable, the message English).</summary>
public static class AgentRefusals
{
    public static readonly DoorRefusal BadCode = new(400, "bad_code", "The code is not valid or has expired."), Unknown = new(401, "unauthorized", "Not signed in."),
        NoPerson = new(404, "unknown_person", "No such person.");
}

/// <summary>
/// The exchange of the one-time code for a token (the old <c>POST /api/agent-link/enroll</c>, same answer: the token and the host). The code is deleted in the statement that reads it, so it works once; a wrong one only costs the address a try (the door counts them). What the agent says
/// about itself is cleaned by <see cref="AgentLabels"/> before anything is stored. The token is in the answer ONCE and stored only as a hash.
/// </summary>
[NoTool("a door for agents, never a tool (TOOL-04)")]
public sealed class RedeemAgentCode(TimeProvider clock, AgentLinks links) : Service<AgentEnrolAsk, DoorAnswer<AgentEnrolled>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Write);

    protected override async ValueTask<Result<DoorAnswer<AgentEnrolled>>> Run(Call<AgentEnrolAsk> c)
    {
        var a = c.In;
        if (!AgentCredentials.LooksLikeCode(a.Code)) return DoorAnswer<AgentEnrolled>.No(AgentRefusals.BadCode);
        var info = new AgentInfo(AgentLabels.Clean(a.Version), AgentLabels.Clean(a.Platform), AgentLabels.CleanText(a.Hostname), AgentLabels.CleanText(a.Os));
        if (await HostStore.RedeemAsync(c.Tx, a.Code!, info, clock.GetUtcNow(), c.Ct) is not { } done) return DoorAnswer<AgentEnrolled>.No(AgentRefusals.BadCode);
        links.Disconnect(done.HostId, done.Role);          // pairing again: the link of the old token of THIS role ends (the agent of the other role stays); a link that is still being set up is caught by StillAgent
        return DoorAnswer<AgentEnrolled>.Yes(new AgentEnrolled(done.Token, done.HostId, done.Role));
    }
}

/// <summary>The agent of a token for the link door (null answer: unknown or removed). One read; the token is compared by its hash.</summary>
[NoTool("a door for agents, never a tool (TOOL-04)")]
public sealed class FindAgent : Service<AgentTokenAsk, DoorAnswer<AgentRow>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Read);

    protected override async ValueTask<Result<DoorAnswer<AgentRow>>> Run(Call<AgentTokenAsk> c)
    {
        if (string.IsNullOrEmpty(c.In.Token) || c.In.Token.Length > AgentCredentials.MaxTokenLength) return DoorAnswer<AgentRow>.No(AgentRefusals.Unknown);
        return await HostStore.FindByTokenAsync(c.Sql, c.In.Token, c.Ct) is { } agent ? DoorAnswer<AgentRow>.Yes(agent) : DoorAnswer<AgentRow>.No(AgentRefusals.Unknown);
    }
}

/// <summary>
/// Whether the token of a link that just registered still belongs to the same agent (host, person and role): asked once after the link is entered in <see cref="AgentLinks"/>, because the token was checked before the hello, which may take seconds,
/// and the agent can be removed or paired again meanwhile. A service of the server itself: the link runs outside the request that opened it. One read, the token compared by its hash.
/// </summary>
public sealed class StillAgent : Service<AgentStillAsk, bool>
{
    public override ServiceInfo Info => ServiceInfo.System(Op.Read);

    protected override async ValueTask<Result<bool>> Run(Call<AgentStillAsk> c) =>
        await HostStore.FindByTokenAsync(c.Sql, c.In.Token, c.Ct) is { } now && now.HostId == c.In.HostId && now.UserId == c.In.UserId && now.Role == c.In.Role;
}

/// <summary>
/// What a link tells the database: the hello (version, platform, host name, system, what it can and allows) and the end of the link (nothing but the time). A service of the server itself: the link calls it while it runs, outside the request that opened it (the request's
/// connection is not held for hours). The host and the person come from the checked token.
/// </summary>
public sealed class TouchAgent(TimeProvider clock) : Service<AgentTouchAsk, None>
{
    public override ServiceInfo Info => ServiceInfo.System(Op.Write);

    protected override async ValueTask<Result<None>> Run(Call<AgentTouchAsk> c)
    {
        await HostStore.TouchAsync(c.Tx, c.In.UserId, c.In.HostId, c.In.Role, c.In.Info, clock.GetUtcNow(), c.Ct);
        return new None();
    }
}

/// <summary>The machines of the person a connected app names (the door for apps, decision 56): only that person's, with the live state of the agents. An unknown person, a blocked one and one with no role in the calling app are one answer.</summary>
[NoTool("a door for connected apps, never a tool (TOOL-04)")]
public sealed class ReadHostsForApp(AgentLinks links, AgentRelease release) : Service<HostsAsk, DoorAnswer<DoorHosts>>
{
    public override ServiceInfo Info => ServiceInfo.Door(Op.Read);

    protected override async ValueTask<Result<DoorAnswer<DoorHosts>>> Run(Call<HostsAsk> c)
    {
        if (await PersonSubs.FindInAppAsync(c.Sql, c.In.Sub, c.In.AppId, c.Ct) is not { } user) return DoorAnswer<DoorHosts>.No(AgentRefusals.NoPerson);
        var latest = release.Latest()?.Version;
        var rows = await HostStore.ListAsync(c.Sql, user, c.Ct);
        return DoorAnswer<DoorHosts>.Yes(new DoorHosts([.. rows.Select(r => HostViews.Of(r, links, latest)).Select(h => new DoorHost(h.Id, h.Name, h.Hostname, h.Os, h.Agent))]));
    }
}
