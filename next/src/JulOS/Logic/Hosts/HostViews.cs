namespace JulOS.Hosts;

/// <summary>Makes what a person or an app is shown from the rows: the stored values of an agent, the live ones while its link is open, and whether it is behind the version this server ships.</summary>
public static class HostViews
{
    public static HostView Of(HostRow row, AgentLinks links, string? latest)
    {
        if (row.Agent is not { } a) return new HostView(row.Id, row.Name, row.Hostname, row.Os, null);
        var live = links.Status(row.Id);
        var version = live?.Version ?? a.Version;
        var platform = live?.Platform ?? a.Platform;
        return new HostView(row.Id, row.Name, live?.Hostname ?? row.Hostname, live?.Os ?? row.Os,
            new AgentView(live is not null, version, platform, HostRules.Kind(platform), live?.Caps ?? a.Caps, live?.Allow ?? a.Allow, a.LastSeen, a.AutoUpdate, HostRules.Outdated(version, latest), AgentLinks.CanUpdate(version)));
    }
}
