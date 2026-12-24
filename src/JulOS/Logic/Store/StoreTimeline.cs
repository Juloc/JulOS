using Base.Ui;

namespace JulOS.Store;

/// <summary>A job of the store as the base's step timeline (decision 150) and the words of how it ended: pure, the words come from the caller.</summary>
public static class StoreTimeline
{
    /// <summary>What a step of the docker app means for the person, in the order the phases are shown; a step nobody knows is <c>work</c> (a text of an outside server never reaches a page, I18N-01).</summary>
    private static readonly string[] Order = ["stop", "remove", "data", "download", "setup", "work", "connect"];

    public static string Phase(string kind, string? key) => (kind, key) switch
    {
        ("uninstall", "stop" or "address") => "stop",
        ("uninstall", "forget" or "remove" or "uninstall") => "remove",
        ("uninstall", "data") => "data",
        ("uninstall", null) => "stop",
        ("connect", "link" or "restart" or "address" or null) => "connect",
        ("uninstall" or "connect", _) => "work",
        (_, "catalog" or "entry" or "pull" or null) => "download",
        (_, "database" or "stack" or "check" or "start" or "up" or "wait" or "address" or "oidc" or "health" or "backup" or "keep" or "copy" or "stop" or "remove") => "setup",
        (_, "link" or "restart") => "connect",
        _ => "work",
    };

    /// <summary>The key of the words for a step.</summary>
    public static string StepKey(string kind, string? key) => "store.stepname." + Phase(kind, key);

    /// <summary>The text key of how a finished job ended, with its values.</summary>
    public static (string Key, (string, string)[] Values) Outcome(InstallRow row) =>
        row.State == "running" ? ("store.running_text", [])
        : row.State == "done" && row.Kind == "uninstall" && row.Outcome == "data_left" ? ("store.done.data_left", [("kept", string.Join(", ", row.Kept ?? []))])
        : row.State == "done" ? (row.Kind == "uninstall" ? "store.done.removed" : "store.done." + (StoreRules.Succeeded(row.Outcome) ? row.Outcome : "ok"), [])
        : row.Outcome is "host_taken" ? ("store.failed.host_taken", [("host", row.Host ?? "")])
        : ("store.failed." + (row.Outcome is "lost" or "timeout" or "not_confirmed" or "link_no_place" ? row.Outcome : row.Kind == "install" ? "other" : "other." + row.Kind), []);

    /// <summary>The steps of a job as what happens for the person (download, set up, connect, done): the docker app's steps of one meaning are one row. Rows before the first unfinished one are done, a failed one is where a step failed; nothing later counts as done.</summary>
    public static StepTimelineView View(InstallRow row, Func<string, string> words, string result)
    {
        var phases = row.Steps.GroupBy(s => Phase(row.Kind, s.Key)).OrderBy(g => Array.IndexOf(Order, g.Key))
            .Select(g => (Name: g.Key, Done: g.All(s => s.State is "done" or "skipped"), Failed: g.Any(s => s.State == "failed"))).ToList();
        if (phases.Count == 0) phases = [(Phase(row.Kind, null), false, false)];
        var done = row.State == "done";
        var failed = row.State == "failed";
        var current = phases.FindIndex(p => !p.Done);
        var broken = phases.FindIndex(p => p.Failed);
        if (failed && broken < 0) broken = current < 0 ? phases.Count - 1 : current;
        var steps = phases.Select((p, i) => Row(p.Name, done ? "done" : failed && i == broken ? "failed" : current < 0 || i < current ? "done" : !failed && i == current ? "running" : "wait")).ToList();
        steps.Add(Row("done", done ? "done" : "wait"));
        return new StepTimelineView(row.State is "done" or "failed" ? row.State : "running", steps, result);

        TimelineStep Row(string name, string state) => new(name, state, "") { Title = words("store.stepname." + name), Untimed = true };
    }

    /// <summary>How far a running job is, as steps done of all.</summary>
    public static (int Done, int Total) Progress(InstallRow row) => (row.Steps.Count(s => s.State is "done" or "skipped"), Math.Max(1, row.Steps.Count));
}
