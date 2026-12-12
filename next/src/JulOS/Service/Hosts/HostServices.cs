using Base.Core;
using Base.Service;

namespace JulOS.Hosts;

// The services of the machines part for a person (docs/HOSTS.md). Every one is of the area User with the permission Session (any signed-in person) and reads or writes only the person's own hosts (DATA-03): a host that is somebody else's is "not there".
// None is a tool: what an AI may do with machines is decided when the apps that work on them exist (TOOL-04).

/// <summary>The list of the person's machines with their agents: stored values, live ones while the link is open, and the version this server ships. ONE statement.</summary>
[NoTool("the list of machines is for the page; apps use the door for machines (decision 56)")]
public sealed class ReadHosts(AgentLinks links, AgentRelease release) : Service<None, HostList>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<HostList>> Run(Call<None> c)
    {
        var latest = release.Latest()?.Version;
        var rows = await HostStore.ListAsync(c.Sql, c.UserId, c.Ct);
        return new HostList([.. rows.Select(r => HostViews.Of(r, links, latest))], latest, HostRules.MaxPerPerson);
    }
}

/// <summary>One machine of the person; "not there" for an id that is not theirs.</summary>
[NoTool("the page of a machine is not a tool")]
public sealed class ReadHost(AgentLinks links, AgentRelease release) : Service<Guid, HostView>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<HostView>> Run(Call<Guid> c) =>
        await HostStore.GetAsync(c.Sql, c.UserId, c.In, c.Ct) is { } row ? HostViews.Of(row, links, release.Latest()?.Version) : HostErrors.Missing;
}

[NoTool("adding a machine is for the page")]
public sealed class AddHost : Service<string, Guid>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override Error? Validate(string input) => HostRules.CheckName(input);

    protected override async ValueTask<Result<Guid>> Run(Call<string> c) =>
        await HostStore.AddAsync(c.Tx, c.UserId, HostRules.CleanName(c.In)!, c.Ct) is { } id ? id : HostErrors.TooMany;
}

[NoTool("renaming a machine is for the page")]
public sealed class RenameHost : Service<HostRename, None>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override Error? Validate(HostRename input) => HostRules.CheckName(input.Name);

    protected override async ValueTask<Result<None>> Run(Call<HostRename> c) =>
        await HostStore.RenameAsync(c.Tx, c.UserId, c.In.Id, HostRules.CleanName(c.In.Name)!, c.Ct) ? new None() : HostErrors.Missing;
}

/// <summary>Deletes a machine with its agent and its codes and closes the agent's open link: the token is no good from now on, so the agent cannot come back.</summary>
[NoTool("deleting a machine is for the page")]
public sealed class DeleteHost(AgentLinks links) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        if (!await HostStore.DeleteAsync(c.Tx, c.UserId, c.In, c.Ct)) return HostErrors.Missing;
        links.Disconnect(c.In);
        return new None();
    }
}

/// <summary>
/// Makes the enrolment codes for a machine, one per role (newer ones end older open ones), and the one command that sets the agents up. The code is shown once: it is the answer to the post, never to a visit. A person gets a few codes a minute (the old limit of ten); the code is 50 bits,
/// used once and valid for 10 minutes, and only its hash is stored.
/// </summary>
[NoTool("an enrolment code is a secret (TOOL-04)")]
public sealed class MakeAgentCode(Hits hits, TimeProvider clock) : Service<AgentCodeAsk, AgentCodeMade>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session) { Secret = true };

    protected override async ValueTask<Result<AgentCodeMade>> Run(Call<AgentCodeAsk> c)
    {
        if (!hits.Allow("agent-code:" + c.UserId, 10, TimeSpan.FromMinutes(1))) return HostErrors.TooManyCodes;
        if (await HostStore.GetAsync(c.Tx, c.UserId, c.In.HostId, c.Ct) is not { } host) return HostErrors.Missing;
        var now = clock.GetUtcNow();
        var (hostCode, desktopCode) = (AgentCredentials.NewCode(), AgentCredentials.NewCode());          // one per role: the installer uses the second only on a machine with a desktop
        if (!await HostStore.NewCodesAsync(c.Tx, c.UserId, host.Id, [(AgentRoute.Host, AgentCredentials.HashCode(hostCode)), (AgentRoute.Desktop, AgentCredentials.HashCode(desktopCode))], now, c.Ct)) return HostErrors.Missing;
        return new AgentCodeMade(host.Id, host.Name, hostCode, desktopCode, now + HostStore.CodeLifetime, HostRules.InstallCommand(c.In.Origin, hostCode, desktopCode));
    }
}

/// <summary>Removes the agent of a machine: its token is no good from now on and a running link is closed.</summary>
[NoTool("removing an agent is for the page")]
public sealed class RemoveAgent(AgentLinks links) : Service<Guid, None>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override async ValueTask<Result<None>> Run(Call<Guid> c)
    {
        if (!await HostStore.RevokeAgentAsync(c.Tx, c.UserId, c.In, c.Ct)) return HostErrors.AgentMissing;
        links.Disconnect(c.In);
        return new None();
    }
}

/// <summary>The switch "update this agent by itself when it connects behind the version of this server" (off to start with). Turned on, an agent that is connected and behind is updated now.</summary>
[NoTool("the switch of an agent is for the page")]
public sealed class SetAgentAutoUpdate(AgentLinks links, AgentUpdater updater) : Service<AgentAutoUpdate, None>
{
    public override ServiceInfo Info => new(Op.Write, Permissions.Session);

    protected override async ValueTask<Result<None>> Run(Call<AgentAutoUpdate> c)
    {
        if (!await HostStore.SetAutoUpdateAsync(c.Tx, c.UserId, c.In.Id, c.In.Enabled, c.Ct)) return HostErrors.AgentMissing;
        if (c.In.Enabled)
            foreach (var link in links.Of(c.In.Id, c.UserId)) _ = Task.Run(() => updater.TryAutoAsync(link));          // at once, when it is connected behind (the commit that follows may still fail: then the next connect is the first try)
        return new None();
    }
}

/// <summary>Orders the connected agent of a machine to update itself. It asks the agent, so it holds no connection (an Execute service, decision 11); the link is found by host AND person, so it is the caller's own agent or none.</summary>
[NoTool("updating an agent is for the page")]
public sealed class UpdateAgent(AgentLinks links, AgentUpdater updater, Hits hits) : Service<Guid, string>
{
    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<string>> Run(Call<Guid> c)
    {
        if (!hits.Allow("agent-update:" + c.UserId, 6, TimeSpan.FromMinutes(1))) return HostErrors.TooManyCodes;
        var connected = links.Of(c.In, c.UserId);
        if (connected.Count == 0) return HostErrors.NotConnected;
        string? version = null;
        UpdateOutcome? failed = null;
        foreach (var link in connected)          // every agent of the machine is ordered, the system service first; one that took the order is a yes
        {
            var outcome = await updater.UpdateAsync(link, c.Ct);
            if (outcome.Ok) version ??= outcome.Version;
            else if (failed is null || failed.Code == "current") failed = outcome;          // the first reason that is not "already current"
        }
        if (version is not null) return version;
        return HostErrors.Update(failed!.Code!);
    }
}
