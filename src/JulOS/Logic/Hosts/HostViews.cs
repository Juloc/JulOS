namespace JulOS.Hosts;

/// <summary>Makes what a person or an app is shown from the rows: the stored values of an agent, the live ones while its link is open, and whether it is behind the version this server ships. A machine with two agents shows both and, as one, the merged one (<see cref="HostView"/>).</summary>
public static class HostViews
{
    public static HostView Of(HostRow row, AgentLinks links, string? latest)
    {
        var views = row.Agents.Select(a => AgentOf(a, links.Status(row.Id, a.Role), latest)).ToList();
        if (views.Count == 0) return new HostView(row.Id, row.Name, row.Hostname, row.Os, null, []);
        var primary = views[0];          // the host role first (HostStore), so this is the agent that answers the host requests
        var live = links.Status(row.Id, primary.Role);
        return new HostView(row.Id, row.Name, live?.Hostname ?? row.Hostname, live?.Os ?? row.Os, Merge(views), views);
    }

    private static AgentView AgentOf(AgentRow a, AgentLinkStatus? live, string? latest)
    {
        var version = live?.Version ?? a.Version;
        var platform = live?.Platform ?? a.Platform;
        return new AgentView(live is not null, version, platform, HostRules.Kind(platform), live?.Caps ?? a.Caps, live?.Allow ?? a.Allow, a.LastSeen, a.AutoUpdate, HostRules.Outdated(version, latest), AgentLinks.CanUpdate(version), a.Role, a.Legacy);
    }

    /// <summary>The agents as one: the first one's values, online when any is, every word, the latest sighting, outdated when any is behind (and updatable when every one that is behind can be).</summary>
    public static AgentView Merge(IReadOnlyList<AgentView> views)
    {
        if (views.Count == 1) return views[0];
        var words = views.SelectMany(v => v.Caps).ToHashSet(StringComparer.Ordinal);
        var behind = views.Where(v => v.Outdated).ToList();
        return views[0] with
        {
            Online = views.Any(v => v.Online),
            Kind = views.Any(v => v.Kind == "desktop") ? "desktop" : "host",
            Caps = [.. AgentLabels.Caps.Where(words.Contains)],
            LastSeen = views.Max(v => v.LastSeen),
            Outdated = behind.Count > 0,
            CanUpdate = behind.All(v => v.CanUpdate),
        };
    }
}
