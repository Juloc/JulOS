using Base.Ui;

namespace JulOS.Store;

/// <summary>A job of the store as the base's step timeline (decision 150) and the words of how it ended: pure, the words come from the caller.</summary>
public static class StoreTimeline
{
    private static readonly string[] Install = ["download", "setup", "connect"], Renew = ["download", "setup"], Connect = ["connect"], Remove = ["stop", "remove"];

    /// <summary>The fixed phases of a kind of job, all shown from the first moment (an update and a repair are a <c>reinstall</c>); "done" stands after them.</summary>
    public static IReadOnlyList<string> Phases(string kind) => kind switch { "uninstall" => Remove, "connect" => Connect, "reinstall" => Renew, _ => Install };

    /// <summary>What a step of the docker app means for the person: always one of <see cref="Phases"/> of the kind, so a step nobody knows never makes a line of its own (and its own word never reaches a page, I18N-01).</summary>
    public static string Phase(string kind, string? key) => (kind, key) switch
    {
        ("uninstall", "stop" or "address" or null) => "stop",
        ("uninstall", _) => "remove",
        ("connect", _) => "connect",
        (_, "catalog" or "entry" or "pull" or null) => "download",
        ("reinstall", _) => "setup",
        (_, "link" or "restart") => "connect",
        _ => "setup",
    };

    /// <summary>The key of the words for a step.</summary>
    public static string StepKey(string kind, string? key) => "store.stepname." + Phase(kind, key);

    /// <summary>The text key of how a finished job ended, with its values.</summary>
    public static (string Key, (string, string)[] Values) Outcome(InstallRow row) =>
        row.State == "running" ? ("store.running_text", [])
        : row.State == "done" && row.Kind == "uninstall" && row.Outcome == "data_left" ? ("store.done.data_left", [("kept", string.Join(", ", row.Kept ?? []))])
        : row.State == "done" ? (row.Kind == "uninstall" ? "store.done.removed" : "store.done." + (StoreRules.Succeeded(row.Outcome) ? row.Outcome : "ok"), [])
        : StoreRules.RenewRefusal(row.Outcome) ? ("store.failed." + row.Outcome, [])
        : row.Outcome is "host_taken" ? ("store.failed.host_taken", [("host", row.Host ?? "")])
        : ("store.failed." + (row.Outcome is "lost" or "timeout" or "not_confirmed" or "link_no_place" ? row.Outcome : row.Kind == "install" ? "other" : "other." + row.Kind), []);

    /// <summary>
    /// A job as what happens for the person: the kind's phases are there from the first moment (also before the docker app has named a single step) and only their state changes. A phase is where its named steps are; the first unfinished one runs, later ones wait, a failed one is
    /// where a step failed. A phase the job turns out not to have stays quiet (grey), so nothing appears, goes or moves.
    /// </summary>
    public static StepTimelineView View(InstallRow row, Func<string, string> words, string result)
    {
        var phases = Phases(row.Kind).Select(name => (Name: name, Steps: row.Steps.Where(s => Phase(row.Kind, s.Key) == name).ToList())).ToList();
        bool Named(int i) => phases[i].Steps.Count > 0;
        bool Complete(int i) => Named(i) && phases[i].Steps.All(s => s.State is "done" or "skipped");
        var done = row.State == "done";
        var failed = row.State == "failed";
        var current = phases.FindIndex(p => p.Steps.Any(s => s.State is not ("done" or "skipped")));
        if (current < 0) current = Math.Max(0, phases.FindLastIndex(p => p.Steps.Count > 0));
        if (failed && phases.FindIndex(p => p.Steps.Any(s => s.State == "failed")) is >= 0 and var broken) current = broken;
        var steps = phases.Select((p, i) => Row(p.Name,
            done ? Named(i) || row.Steps.Count == 0 ? "done" : "wait"
            : i < current ? Named(i) ? "done" : "wait"
            : i == current ? failed ? "failed" : Complete(i) && i != phases.FindLastIndex(x => x.Steps.Count > 0) ? "done" : "running"
            : "wait")).ToList();
        steps.Add(Row("done", done ? "done" : "wait"));
        return new StepTimelineView(row.State is "done" or "failed" ? row.State : "running", steps, result);

        TimelineStep Row(string name, string state) => new(name, state, "") { Title = words("store.stepname." + name), Untimed = true };
    }

    /// <summary>How far a running job is, of 100: the docker app's own figure when it says one, else the share of the kind's phases that are finished.</summary>
    public static int Percent(InstallRow row)
    {
        if (row.Percent is { } said) return Math.Clamp(said, 0, 100);
        var phases = Phases(row.Kind);
        return phases.Count(name => row.Steps.Any(s => Phase(row.Kind, s.Key) == name) && row.Steps.Where(s => Phase(row.Kind, s.Key) == name).All(s => s.State is "done" or "skipped")) * 100 / phases.Count;
    }
}
