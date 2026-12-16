using Base.Core;
using Base.Service;
using JulOS.Hub;
using JulOS.Tools;

namespace JulOS.Hosts;

// The two services behind the agent door for apps (decision 57): the read that says whose machine it is, and the forwarding, which holds no connection while the agent answers.

/// <summary>Whose machine is this host, for the person an app names. An unknown person, a person with no role in the calling app, a host of somebody else and an unknown host are the same answer (404); a machine without an agent is 409 <c>no_agent</c>.</summary>
[NoTool("a door for connected apps, never a tool (TOOL-04)")]
public sealed class ResolveForwardTarget : Service<ForwardAsk, DoorAnswer<ForwardTarget>>
{
    public static readonly DoorRefusal NotFound = new(404, "not_found", "Not found."), NoAgent = new(409, "no_agent", "No agent is set up on this machine.");

    public override ServiceInfo Info => ServiceInfo.Door(Op.Read);

    protected override async ValueTask<Result<DoorAnswer<ForwardTarget>>> Run(Call<ForwardAsk> c)
    {
        if (await PersonSubs.FindInAppAsync(c.Sql, c.In.Sub, c.In.AppKey, c.Ct) is not { } user) return DoorAnswer<ForwardTarget>.No(AgentRefusals.NoPerson);
        if (await HostStore.GetAsync(c.Sql, user, c.In.HostId, c.Ct) is not { } host) return DoorAnswer<ForwardTarget>.No(NotFound);
        return host.Agent is null ? DoorAnswer<ForwardTarget>.No(NoAgent) : DoorAnswer<ForwardTarget>.Yes(new ForwardTarget(user, [.. host.Agents.Select(a => a.Role)]));
    }
}

/// <summary>
/// Sends an app's request to the connected agent of the machine as ONE <c>req</c> frame and gives the agent's answer back unchanged. The server does not read path or body beyond <see cref="AgentForwardRules"/>; the level <c>agents.control</c> is not applied here (decision 57).
/// The ask carries the person the first service found (<see cref="ForwardTarget"/>): the link is found by host AND person, so it is that person's agent or none.
/// </summary>
[NoTool("a door for connected apps, never a tool (TOOL-04)")]
public sealed class ForwardAgentRequest(AgentLinks links, ForwardGates gates, Hits hits) : Service<ForwardRun, DoorAnswer<ForwardAnswer>>
{
    public static readonly DoorRefusal BadMethod = new(400, "bad_method", "method must be GET, POST, PUT or DELETE."),
        BadPath = new(400, "bad_path", "path must start with /v1/, be at most 512 printable characters and contain no blank, .., // or #."),
        BadBody = new(400, "bad_body", "body must be at most 256 KiB."), BadTimeout = new(400, "bad_timeout", "timeout must be 1 to 120 seconds."),
        Offline = new(409, "agent_offline", "The agent is not connected."), TimedOut = new(504, "agent_timeout", "The agent did not answer in time."),
        BadAnswer = new(502, "agent_bad_answer", "The agent's answer was too large."), Busy = new(429, "busy", "Too many requests to this machine are running.", 2),
        Rate = new(429, "rate_limited", "Too many requests, slow down.", 15);

    public override ServiceInfo Info => ServiceInfo.Door(Op.Execute);

    protected override async ValueTask<Result<DoorAnswer<ForwardAnswer>>> Run(Call<ForwardRun> c)
    {
        var (ask, user) = (c.In.Ask, c.In.UserId);
        static Result<DoorAnswer<ForwardAnswer>> No(DoorRefusal r) => DoorAnswer<ForwardAnswer>.No(r);
        if (!AgentForwardRules.MethodOk(ask.Method)) return No(BadMethod);
        if (!AgentForwardRules.PathOk(ask.Path)) return No(BadPath);
        if (!AgentForwardRules.BodyOk(ask.Body)) return No(BadBody);
        if (AgentForwardRules.Timeout(ask.TimeoutSeconds) is not { } timeout) return No(BadTimeout);
        if (!hits.Allow("agent-forward:" + ask.AppKey.ToString("N"), AgentForwardRules.PerMinute, TimeSpan.FromMinutes(1))) return No(Rate);
        if (links.For(ask.HostId, user, ask.Path!, c.In.Roles) is not { } link) return No(Offline);          // by role: /v1/host/* to the system service, the rest to the session (AgentRoute)
        using var place = gates.TryEnter(ask.HostId);
        if (place is null) return No(Busy);
        try
        {
            var reply = await link.RequestAsync(new HttpMethod(ask.Method!), ask.Path!, ask.Body, timeout, c.Ct);
            return DoorAnswer<ForwardAnswer>.Yes(new ForwardAnswer(reply.Status, reply.Json));
        }
        catch (AgentUnavailableException e)
        {
            return No(e.Failure switch { AgentFailure.Timeout => TimedOut, AgentFailure.TooLarge => BadAnswer, _ => Offline });
        }
    }
}
