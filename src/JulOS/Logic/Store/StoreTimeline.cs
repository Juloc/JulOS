using Base.Ui;

namespace JulOS.Store;

/// <summary>A job of the store as the base's step timeline (decision 150) and the words of how it ended: pure, the words come from the caller.</summary>
public static class StoreTimeline
{
    private static readonly string[] Known = ["catalog", "stack", "start", "address", "link", "database", "health", "stop", "remove", "uninstall", "restart"];

    /// <summary>The key of a step's name in our words; a step the contract does not name shows as "Starting" (I18N-01: a text of an outside server never reaches a page).</summary>
    public static string StepKey(string key) => "store.stepname." + (Known.Contains(key) ? key : "start");

    /// <summary>The text key of how a finished job ended, with its values.</summary>
    public static (string Key, (string, string)[] Values) Outcome(InstallRow row) =>
        row.State == "running" ? ("store.running_text", [])
        : row.State == "done" && row.Kind == "uninstall" && row.Outcome == "data_left" ? ("store.done.data_left", [("kept", string.Join(", ", row.Kept ?? []))])
        : row.State == "done" ? (row.Kind == "uninstall" ? "store.done.removed" : "store.done." + (StoreRules.Succeeded(row.Outcome) ? row.Outcome : "ok"), [])
        : row.Outcome is "host_taken" ? ("store.failed.host_taken", [("host", row.Host ?? "")])
        : ("store.failed." + (row.Outcome is "lost" or "timeout" or "not_confirmed" or "link_no_place" ? row.Outcome : row.Kind == "install" ? "other" : "other." + row.Kind), []);

    /// <summary>The steps the docker app reported, at most ten and each key once; before it reports any, one step that waits.</summary>
    public static StepTimelineView View(InstallRow row, Func<string, string> words, string result)
    {
        var steps = row.Steps.DistinctBy(s => s.Key).Take(10).Select(s => new TimelineStep(s.Key, s.State switch { "run" => "running", "done" or "skipped" => "done", "failed" => "failed", _ => "wait" }, "") { Title = words(StepKey(s.Key)), Untimed = true }).ToList();
        if (steps.Count == 0) steps = [new TimelineStep("start", row.State == "running" ? "running" : row.State == "done" ? "done" : "failed", "") { Title = words("store.stepname.start"), Untimed = true }];
        return new StepTimelineView(row.State is "done" or "failed" ? row.State : "running", steps, result);
    }

    /// <summary>How far a running job is, as steps done of all.</summary>
    public static (int Done, int Total) Progress(InstallRow row) => (row.Steps.Count(s => s.State is "done" or "skipped"), Math.Max(1, row.Steps.Count));
}
