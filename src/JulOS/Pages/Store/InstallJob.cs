using Base.Ui;

namespace JulOS.Store;

/// <summary>
/// The live channel of the store's jobs (decision 679): the worker's poll tells it when a job moved, and a list asks its part again (the installed apps, the first setup's panel). <see cref="Progress"/> is the store's row of a job as the base's <see cref="JobProgress"/>.
/// The words of the steps are <c>store.stepname.&lt;key&gt;</c> (the contract's steps, in our words; any other step name of the docker app shows as "Starting", I18N-01).
/// </summary>
public static class InstallJob
{
    public const string RegionName = "install-job", Stream = "/api/live/store/installs", Topic = "store.installs";

    private static readonly string[] KnownSteps = ["catalog", "stack", "start", "address", "link", "database", "health", "stop", "remove", "uninstall", "restart"];

    /// <summary>What the store kept of the job: the step that runs (else the first that is not done), how many are done of how many, and for a failed one the code of the outcome that has a text.</summary>
    public static JobProgress Progress(InstallRow row)
    {
        var steps = row.Steps;
        var current = steps.FirstOrDefault(s => s.State == "run") ?? steps.FirstOrDefault(s => s.State is not ("done" or "skipped"));
        var step = current is not null && Array.IndexOf(KnownSteps, current.Key) >= 0 ? current.Key : null;
        var error = row.Outcome is "lost" or "timeout" or "not_confirmed" ? row.Outcome : null;
        return new JobProgress(row.State, step, steps.Count(s => s.State is "done" or "skipped"), steps.Count, error);
    }
}
