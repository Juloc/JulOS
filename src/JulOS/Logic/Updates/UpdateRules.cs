using System.Text.RegularExpressions;
using JulOS.Hosts;
using JulOS.Store;

namespace JulOS.Updates;

/// <summary>
/// The pure rules of the updates list (docs/UPDATES-DOOR.md): which updates wait, the ids, the flags where they are known, who may see and start what, and how two versions compare. No database, no network (CODE-03).
/// An update waits only when BOTH versions are readable and the new one is higher: a tag that is no version (<c>latest</c>) never makes one up.
/// </summary>
public static partial class UpdateRules
{
    public const string App = "app", Agent = "agent", Julos = "julos";
    public const string Ready = "ready", Running = "running", Done = "done", PutBack = "put_back", Failed = "failed";

    /// <summary>What the door calls a running one whose docker job waits for a person's answer (not kept as a state of the rows: <c>update_jobs.asks</c>).</summary>
    public const string Asks = "asks";

    /// <summary>The name of the machine the store apps and JulOS itself run on, as the list names it (they have no host row of their own).</summary>
    public const string ServerMachine = "JulOS";

    /// <summary>The longest name of an item (the column of <c>update_items</c>).</summary>
    public const int MaxName = 200;

    /// <summary>The longest id of an item (the column of <c>update_items</c>).</summary>
    public const int MaxId = 80;

    public static string AppId(string app) => app == Julos ? Julos : "app:" + app;
    public static string AgentId(Guid host) => "agent:" + host.ToString("D");

    [GeneratedRegex(@"^v?(\d+(?:\.\d+){0,3})(?:-([0-9A-Za-z.-]+))?(?:\+[0-9A-Za-z.-]+)?$")]
    private static partial Regex VersionShape();

    /// <summary>Whether a text is a version this door compares: up to four numbers, an optional pre-release (<c>-dev.28</c>) and build part. At most 64 characters.</summary>
    public static bool VersionOk(string? v) => v is { Length: > 0 and <= 64 } && VersionShape().IsMatch(v);

    /// <summary>Compares two versions (semantic order: <c>1.0.1-dev.28</c> is below <c>1.0.1</c>, <c>dev.9</c> below <c>dev.10</c>); null when either is no version.</summary>
    public static int? Compare(string? a, string? b)
    {
        if (!VersionOk(a) || !VersionOk(b)) return null;
        var (ma, mb) = (VersionShape().Match(a!), VersionShape().Match(b!));
        var (na, nb) = (Numbers(ma.Groups[1].Value), Numbers(mb.Groups[1].Value));
        for (var i = 0; i < 4; i++) if (na[i] != nb[i]) return na[i].CompareTo(nb[i]) < 0 ? -1 : 1;
        var (pa, pb) = (ma.Groups[2].Success ? ma.Groups[2].Value : null, mb.Groups[2].Success ? mb.Groups[2].Value : null);
        if (pa is null && pb is null) return 0;
        if (pa is null) return 1;
        if (pb is null) return -1;
        var (ia, ib) = (pa.Split('.'), pb.Split('.'));
        for (var i = 0; i < Math.Min(ia.Length, ib.Length); i++)
        {
            var (x, y) = (ia[i], ib[i]);
            var (xn, yn) = (x.All(char.IsAsciiDigit), y.All(char.IsAsciiDigit));
            int c = xn && yn ? CompareNumbers(x, y) : xn ? -1 : yn ? 1 : string.CompareOrdinal(x, y);
            if (c != 0) return c < 0 ? -1 : 1;
        }
        return ia.Length.CompareTo(ib.Length) switch { < 0 => -1, > 0 => 1, _ => 0 };
    }

    private static long[] Numbers(string core)
    {
        var parts = core.Split('.');
        return [.. Enumerable.Range(0, 4).Select(i => i < parts.Length && long.TryParse(parts[i], out var n) ? n : 0)];
    }

    private static int CompareNumbers(string x, string y)          // digits of any length: shorter (without leading zeros) is smaller
    {
        x = x.TrimStart('0'); y = y.TrimStart('0');
        return x.Length != y.Length ? x.Length.CompareTo(y.Length) : string.CompareOrdinal(x, y);
    }

    public static bool IsNewer(string? latest, string? running) => Compare(latest, running) is > 0;

    /// <summary>
    /// The store apps (and JulOS itself) whose catalog version is higher than the one that runs. An app that is not installed, a foreign one, a leftover, or one whose running version the docker app does not say (or that is no version) waits for nothing here.
    /// The flags: <c>restart</c> is true (the stack is rolled out again); <c>security</c> is false, because the catalog does not say (an unknown flag is never a guess).
    /// </summary>
    /// <remarks>An app whose own settings a renew would lose (<see cref="DockerApp.RenewKeeps"/> not said) is listed like a system app: it waits, but nothing starts it.</remarks>
    public static List<UpdateItem> WaitingApps(IEnumerable<DockerApp> apps) =>
        [.. apps.Where(a => a.Installed && !a.Foreign && !a.Leftover && IsNewer(a.Version, a.RunningVersion))
            .Select(a => new UpdateItem(AppId(a.Id), a.Id == Julos ? Julos : App, null, ServerMachine, a.Id, Name(a.Label, a.Id), a.RunningVersion, a.Version!, Security: false, Restart: true, Size: null, System: StoreRules.IsSystem(a.Id, a.System) || !a.RenewKeeps, Ready, null, null))];

    /// <summary>Whether an agent of this version is behind the shipped file and old enough to take the order (<see cref="AgentLinks.CanUpdate"/>).</summary>
    public static bool AgentBehind(string? version, string latest) => AgentLinks.CanUpdate(version) && AgentLinks.IsNewer(latest, version);

    /// <summary>One item per machine with ANY agent behind the shipped file; <c>from</c> is the oldest version that is behind.</summary>
    public static List<UpdateItem> WaitingAgents(IEnumerable<AgentCandidate> agents, AgentFile? latest) =>
        latest is null ? [] : [.. agents.Where(a => AgentBehind(a.Version, latest.Version)).GroupBy(a => a.HostId)
            .Select(g => g.OrderBy(a => AgentLinks.TryParseVersion(a.Version)).First())
            .Select(a => new UpdateItem(AgentId(a.HostId), Agent, a.HostId, a.Name, null, "JulOS agent", a.Version, latest.Version, Security: false, Restart: true, latest.Size, System: false, Ready, null, a.UserId))];

    /// <summary>A name as the list's columns take it: no control characters, at most 200 characters (the docker app's labels may be longer).</summary>
    public static string Name(string text, string fallback)
    {
        var clean = new string([.. text.Where(c => !char.IsControl(c))]);
        if (clean.Length > MaxName) clean = clean[..(char.IsHighSurrogate(clean[MaxName - 1]) ? MaxName - 1 : MaxName)];
        return clean.Length > 0 ? clean : fallback;
    }

    /// <summary>The centre's owner sees every item; another person only the agents of their own machines.</summary>
    public static bool CanSee(UpdateItem item, Guid person, bool owner) => owner || (item.Kind == Agent && item.UserId == person);

    public static List<UpdateItem> Visible(IEnumerable<UpdateItem> items, Guid person, bool owner) => [.. items.Where(i => CanSee(i, person, owner))];

    /// <summary>The count a tray key shows: the items of the list that wait to be started.</summary>
    public static int Count(IEnumerable<UpdateItem> items) => items.Count(i => i.State == Ready);

    /// <summary>Why an item cannot be started now (a fixed code), or null. JulOS itself and the system apps have no button until the docker app has its door (<c>not_yet</c>); a running one is <c>running</c>, a finished one <c>done</c> (a second start answers its job).</summary>
    public static string? StartRefusal(UpdateItem item) =>
        item.Kind == Julos || (item.Kind == App && item.System) ? "not_yet" : item.State == Running ? "running" : item.State == Done ? "done" : null;

    /// <summary>The kind of notice an end of a job gives: <c>done</c>, <c>put_back</c>, or none (a failure is on the list, nobody is pushed).</summary>
    public static string? EndNotice(string jobState) => jobState switch { Done => "done", PutBack => "put_back", _ => null };
}
