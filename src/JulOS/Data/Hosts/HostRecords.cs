namespace JulOS.Hosts;

/// <summary>An agent as the database holds it: only the token's hash is stored (and never read back here). <see cref="Role"/> is <c>host</c> or <c>desktop</c> (<see cref="AgentRoute"/>): a machine has at most one agent of each. <see cref="Legacy"/> is set by the server for the agents that were enrolled before the roles existed (migration 011) and never by what an agent says.</summary>
public sealed record AgentRow(Guid HostId, Guid UserId, DateTimeOffset CreatedAt, DateTimeOffset? LastSeen, string? Version, string? Platform, IReadOnlyList<string> Caps, IReadOnlyList<string> Allow, bool AutoUpdate, string Control, string Role, bool Legacy = false);

/// <summary>A host of a person with its agents (none, one or two: the host role first). <see cref="Agent"/> is the one that answers the host requests: the host role, else the only other one.</summary>
public sealed record HostRow(Guid Id, string Name, string? Hostname, string? Os, DateTimeOffset CreatedAt, IReadOnlyList<AgentRow> Agents)
{
    public AgentRow? Agent => Agents.FirstOrDefault(a => a.Role == AgentRoute.Host) ?? Agents.FirstOrDefault();
}

/// <summary>What the person sees of an enrolled agent: the stored values, and the live ones while its link is open (<see cref="Online"/>). <see cref="Legacy"/> is the row's flag (enrolled before the roles): only such an agent is asked in the place of the other role (<see cref="AgentRoute.Pick{T}"/>).</summary>
public sealed record AgentView(bool Online, string? Version, string? Platform, string Kind, IReadOnlyList<string> Caps, IReadOnlyList<string> Allow, DateTimeOffset? LastSeen, bool AutoUpdate, bool Outdated, bool CanUpdate, string Role = AgentRoute.Host, bool Legacy = false);

/// <summary>
/// A machine as a person or an app sees it. <see cref="Agent"/> is the machine as ONE agent, the shape every list and the door for apps have always had: the values of the agent that answers the host requests (the host role, else the only other one), online when
/// any agent is, with the words of all of them and kind <c>desktop</c> when one of them is a session. <see cref="Agents"/> are the agents themselves, the host role first (the two lines of the host page).
/// </summary>
public sealed record HostView(Guid Id, string Name, string? Hostname, string? Os, AgentView? Agent, IReadOnlyList<AgentView> Agents);

public sealed record HostList(IReadOnlyList<HostView> Hosts, string? LatestAgent, int Max);

public sealed record HostRename(Guid Id, string? Name);
public sealed record AgentAutoUpdate(Guid Id, bool Enabled);

/// <summary>An enrolment code, shown once: the code of the system service (<c>Code</c>), the one of the session agent, when they end and the one command that sets the agents up with both. A machine without a desktop uses only the first.</summary>
public sealed record AgentCodeMade(Guid HostId, string HostName, string Code, string DesktopCode, DateTimeOffset ExpiresAt, string Command);

public sealed record AgentCodeAsk(Guid HostId, string Origin);

/// <summary>What the enrolment door passes to its service: the code and what the agent says about itself (every value is cleaned by <see cref="AgentLabels"/>).</summary>
public sealed record AgentEnrolAsk(string? Code, string? Version, string? Platform, string? Hostname, string? Os);
public sealed record AgentEnrolled(string Token, Guid HostId, string Role);

/// <summary>What the link door asks: the agent of a token (the token itself is never kept).</summary>
public sealed record AgentTokenAsk(string Token);

/// <summary>The agent a link was opened for: asked again, after the link registered, whether this token still belongs to it.</summary>
public sealed record AgentStillAsk(string Token, Guid HostId, Guid UserId, string Role);

/// <summary>A touch: what the agent said in its hello (or nothing, when its link ended).</summary>
public sealed record AgentTouchAsk(Guid UserId, Guid HostId, string Role, AgentInfo Info);

/// <summary>One person's asks at the door for apps: the sub as sent and the connected app whose key called (the person must hold a role in that app).</summary>
public sealed record HostsAsk(string? Sub, Guid AppId);

/// <summary>One machine as an app sees it (docs/HOSTS-DOOR.md): the agent is null when none is enrolled.</summary>
public sealed record DoorHost(Guid Id, string Name, string? Hostname, string? Os, AgentView? Agent);          // the door writes the merged agent only: its shape does not change with two agents
public sealed record DoorHosts(IReadOnlyList<DoorHost> Hosts);

/// <summary>An app's request for the agent of one machine, as the door read it (docs/AGENT-DOOR.md; <c>AppKey</c> is the connected app whose key called): the checks of its shape are <see cref="AgentForwardRules"/>.</summary>
public sealed record ForwardAsk(string? Sub, Guid HostId, Guid AppKey, string? Method, string? Path, string? Body, int? TimeoutSeconds);

/// <summary>Whose machine it is, once the person and the host are known to belong together.</summary>
public sealed record ForwardTarget(Guid UserId, IReadOnlyList<string> Roles);

/// <summary>The agent's answer as it came: its status and its JSON, unchanged.</summary>
public sealed record ForwardAnswer(int Status, string Json);

/// <summary>The request together with the person it was resolved to.</summary>
public sealed record ForwardRun(ForwardAsk Ask, Guid UserId, IReadOnlyList<string> Roles);
