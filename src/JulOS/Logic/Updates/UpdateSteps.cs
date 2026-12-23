using JulOS.Store;

namespace JulOS.Updates;

/// <summary>What a job of the docker app says, in the words of the door: the five steps, the state of the whole job (<c>running</c>, <c>done</c>, <c>put_back</c>, <c>failed</c>) and the fixed outcome code once it ended.</summary>
public sealed record UpdateProgress(IReadOnlyList<UpdateStep> Steps, string State, string? Outcome, bool Asks = false);

/// <summary>
/// The five fixed steps of every update (<c>backup</c>, <c>download</c>, <c>install</c>, <c>restart</c>, <c>check</c>) with the lines known in advance, and how what a source says becomes them (pure, docs/UPDATES-DOOR.md).
/// A reinstall at the docker app has the steps <c>catalog</c>, <c>stack</c>, <c>start</c>, <c>address</c> (docker app INSTALL-CONTRACT): they become download, install, restart and check. Nothing in the job is a backup step: the docker app keeps the running version
/// in the history before the new one is saved, so the step <c>backup</c> is SIMULATED: it runs while the job has not shown a step yet and is done from the first step on. Where a source says less, a step is partial (its first line runs), never more:
/// the end (<c>done</c> for every step) is only shown when the source's outcome says the update worked, and the step <c>check</c> never reads done before that.
/// </summary>
public static class UpdateSteps
{
    public static readonly string[] Keys = ["backup", "download", "install", "restart", "check"];

    public const string Wait = "wait", Run = "running", Done = "done", Failed = "failed";

    // the lines per kind and step, known in advance: (key, English text). The keys are stable, the text is English like every answer of a door.
    private static readonly Dictionary<string, (string Key, string Text)[]> AppLines = new()
    {
        ["backup"] = [("keep", "Keep the running version"), ("data", "Leave the data untouched")],
        ["download"] = [("catalog", "Read the new version from the catalog"), ("image", "Fetch the new image")],
        ["install"] = [("save", "Save the new version of the stack"), ("check", "Check the stack file")],
        ["restart"] = [("start", "Start the new containers"), ("healthy", "Wait until they are healthy")],
        ["check"] = [("address", "Check the address"), ("version", "Confirm the new version runs")],
    };

    private static readonly Dictionary<string, (string Key, string Text)[]> AgentLines = new()
    {
        ["backup"] = [("none", "Nothing to back up: the agent keeps no data")],
        ["download"] = [("fetch", "Fetch the new agent file from JulOS")],
        ["install"] = [("verify", "Check the sum of the file"), ("replace", "Replace the agent")],
        ["restart"] = [("restart", "Restart the agent"), ("reconnect", "Wait until it connects again")],
        ["check"] = [("version", "Confirm the new version")],
    };

    private static (string Key, string Text)[] LinesOf(string kind, string step) => (kind == UpdateRules.Agent ? AgentLines : AppLines)[step];

    /// <summary>The lines of a step in a state: wait and done are the same for every line; a running or failed step shows its first line so (partial), the rest wait.</summary>
    public static UpdateLine[] Lines(string kind, string step, string state) =>
        [.. LinesOf(kind, step).Select((l, i) => new UpdateLine(l.Key, l.Text, state is Run or Failed ? (i == 0 ? state : Wait) : state))];

    private static UpdateStep Make(string kind, string key, string state, UpdateStep? before, DateTimeOffset now) =>
        new(key, state, Lines(kind, key, state), before?.Done, before?.Total, before?.Unit,
            before?.StartedAt ?? (state != Wait ? now : null), before?.EndedAt ?? (state is Done or Failed ? now : null));

    /// <summary>All five steps waiting (the list shows a job that has not begun, and the first look of a job).</summary>
    public static List<UpdateStep> Waiting(string kind) => [.. Keys.Select(k => new UpdateStep(k, Wait, Lines(kind, k, Wait)))];

    /// <summary>The first look of a job of a store app just started: the simulated step <c>backup</c> runs, the others wait.</summary>
    public static List<UpdateStep> Starting(string kind, DateTimeOffset now) => [.. Keys.Select(k => Make(kind, k, k == "backup" ? Run : Wait, null, now))];

    /// <summary>The code an outcome of the docker app is kept as: its own fixed word (lower case letters and underscores, like <c>rolled_back</c> or <c>not_running</c>), anything else is <c>failed</c>; never a text of the other server.</summary>
    public static string OutcomeCode(string? outcome) => outcome is { Length: >= 1 and <= 40 } && outcome.All(ch => char.IsAsciiLetterLower(ch) || ch == '_') ? outcome : "failed";

    private static string Source(string? s) => s switch { "run" => Run, "done" => Done, "failed" => Failed, _ => Wait };

    /// <summary>
    /// The steps and the state of a job of the docker app. <paramref name="before"/> are the steps kept from the last look (the times are kept). Rules: a step the job marks <c>skipped</c> is done when the outcome says the update worked, else it waits; with an outcome that says it worked
    /// (<see cref="StoreRules.Succeeded"/>) every step is done; <c>rolled_back</c> is state <c>put_back</c>; any other outcome is <c>failed</c> and the step that ran (else the first not done) is the one that failed; without an outcome no step is done that the job did not mark, and the check
    /// reads running at most.
    /// </summary>
    public static UpdateProgress FromDocker(DockerJob job, IReadOnlyList<UpdateStep>? before, DateTimeOffset now)
    {
        var ended = job.Outcome is not null;
        var ok = StoreRules.Succeeded(job.Outcome);
        string St(string key)
        {
            var s = job.Steps.FirstOrDefault(x => x.Key == key)?.State;
            return s == "skipped" ? (ok ? Done : Wait) : Source(s);
        }
        string[] mapped = [Wait, St("catalog"), St("stack"), St("start"), St("address")];
        mapped[0] = mapped[1] != Wait || ended ? Done : Run;          // simulated: the running version stays in the docker app's history
        if (!ended && mapped[4] == Done) mapped[4] = Run;          // the steps are done, the outcome is not said yet
        string state;
        if (!ended) state = UpdateRules.Running;
        else if (ok) { state = UpdateRules.Done; mapped = [.. mapped.Select(_ => Done)]; }
        else
        {
            state = job.Outcome == "rolled_back" ? UpdateRules.PutBack : UpdateRules.Failed;
            for (var i = 0; i < mapped.Length; i++) if (mapped[i] == Run) mapped[i] = Failed;
            if (!mapped.Contains(Failed) && Array.FindIndex(mapped, m => m != Done) is var at and >= 0) mapped[at] = Failed;
        }
        var steps = Keys.Select((k, i) => Make(UpdateRules.App, k, mapped[i], before?.FirstOrDefault(b => b.Key == k), now)).ToList();
        return new UpdateProgress(steps, state, ended ? (ok ? "ok" : OutcomeCode(job.Outcome)) : null, Asks: !ended && job.Question is not null);
    }

    /// <summary>An order whose job the docker app never named, and the app runs the new version: every step is done.</summary>
    public static UpdateProgress Confirmed(string kind, IReadOnlyList<UpdateStep> before, DateTimeOffset now) =>
        new([.. Keys.Select(k => Make(kind, k, Done, before.FirstOrDefault(b => b.Key == k), now))], UpdateRules.Done, "ok");

    /// <summary>A job that ended without a word of its source (the docker app lost it, or it never ended): what was done stays done, the step that ran (else the first not done) failed, the outcome is the code given (<c>lost</c>, <c>timeout</c>).</summary>
    public static UpdateProgress Gave(string kind, IReadOnlyList<UpdateStep> before, string outcome, DateTimeOffset now)
    {
        var mapped = Keys.Select(k => before.FirstOrDefault(b => b.Key == k)?.State ?? Wait).Select(m => m == Run ? Failed : m).ToArray();
        if (!mapped.Contains(Failed) && Array.FindIndex(mapped, m => m != Done) is var at and >= 0) mapped[at] = Failed;
        return new UpdateProgress([.. Keys.Select((k, i) => Make(kind, k, mapped[i], before.FirstOrDefault(b => b.Key == k), now))], UpdateRules.Failed, outcome);
    }

    /// <summary>The phases of an agent's update: the order was taken (the agent fetched, checked and replaced its file before it answered), or it came back with the version.</summary>
    public enum AgentPhase { Ordered, Reconnected, NoReconnect }

    /// <summary>The steps of an agent update: the order is taken (<c>restart</c> runs: the agent restarts and connects again), the agent connected again with the version (everything done), or it did not (<c>restart</c> failed, outcome <c>no_reconnect</c>).</summary>
    public static UpdateProgress FromAgent(AgentPhase phase, IReadOnlyList<UpdateStep>? before, DateTimeOffset now)
    {
        string[] mapped = phase switch
        {
            AgentPhase.Ordered => [Done, Done, Done, Run, Wait],
            AgentPhase.Reconnected => [Done, Done, Done, Done, Done],
            _ => [Done, Done, Done, Failed, Wait],
        };
        var steps = Keys.Select((k, i) => Make(UpdateRules.Agent, k, mapped[i], before?.FirstOrDefault(b => b.Key == k), now)).ToList();
        return phase switch
        {
            AgentPhase.Ordered => new UpdateProgress(steps, UpdateRules.Running, null),
            AgentPhase.Reconnected => new UpdateProgress(steps, UpdateRules.Done, "ok"),
            _ => new UpdateProgress(steps, UpdateRules.Failed, "no_reconnect"),
        };
    }

    /// <summary>The share of the work done, 0 to 1: a done step counts one, a running one a half. A failed job keeps what it reached.</summary>
    public static double Fraction(IReadOnlyList<UpdateStep> steps) =>
        steps.Count == 0 ? 0 : Math.Round(steps.Sum(s => s.State == Done ? 1.0 : s.State == Run ? 0.5 : 0.0) / steps.Count, 2);
}
