using Base.Core;

namespace JulOS.Hosts;

/// <summary>The pure rules of the machines part: the name of a host, the cap per person, the command that sets an agent up, and what the person is told about an agent's version.</summary>
public static class HostRules
{
    public const int MaxPerPerson = 20, MaxName = 60;

    /// <summary>What the server may order of an agent (the column <c>agents.control</c>): nothing but reading, updates and logs, or everything. Nothing in this app sets it; the apps of step 6c will, and the import carries what the old JulOS had.</summary>
    public static readonly string[] Levels = ["read", "updates", "full"];

    /// <summary>The cleaned name, or null when it is not 1 to 60 characters without control characters.</summary>
    public static string? CleanName(string? name)
    {
        name = name?.Trim() ?? "";
        return name.Length is < 1 or > MaxName || name.Any(char.IsControl) ? null : name;
    }

    /// <summary>Checks a name and names the field when it is wrong (FORM-02).</summary>
    public static Error? CheckName(string? name, string field = "name") =>
        CleanName(name) is null ? new Error(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string> { [field] = "host.name" }) : null;

    /// <summary>
    /// The one command for the machine (as the old JulOS showed it, now with a code for each of the two agents a machine with a desktop gets, decision 93): it downloads the installer from THIS server into a file (so it can be read before it runs, nothing is piped blind into a shell) and starts it with sudo. The sudo password is typed by the person in their own terminal.
    /// An address of plain http that is not this machine needs <c>--allow-http</c> (the installer refuses it otherwise).
    /// </summary>
    public static string InstallCommand(string origin, string hostCode, string desktopCode)
    {
        var http = origin.StartsWith("http:", StringComparison.Ordinal) && !LocalHttp(origin);
        return $"curl -fsSL {origin}/agent-files/install-agent.sh -o julos-install-agent.sh && sudo sh julos-install-agent.sh --server {origin} --code-host {hostCode} --code-desktop {desktopCode}{(http ? " --allow-http" : "")}";
    }

    private static bool LocalHttp(string origin) =>
        Uri.TryCreate(origin, UriKind.Absolute, out var u) && u.Host is "localhost" or "127.0.0.1" or "[::1]";

    /// <summary>"desktop" or "host" (an agent without a desktop), from the platform it reports.</summary>
    public static string Kind(string? platform) => AgentLabels.KindOf(platform);

    /// <summary>The version is behind the one this server ships (both must be readable).</summary>
    public static bool Outdated(string? version, string? latest) => AgentLinks.IsNewer(latest, version);
}
