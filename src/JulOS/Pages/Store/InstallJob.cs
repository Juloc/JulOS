using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>
/// The live progress of one install on its page (decision 679, the base's <see cref="JobPanel"/>): the row of the store as a <see cref="JobProgress"/>, the region around the panel and the one stream the poll of the store tells when a job moved.
/// The words of the steps are <c>store.stepname.&lt;key&gt;</c> and <c>.n</c> (the contract's steps, in our words; any other step name of the docker app shows as "Starting", I18N-01).
/// </summary>
public static class InstallJob
{
    public const string RegionName = "install-job", Stream = "/api/live/store/installs", PartAt = "/store/installs/panel", Topic = "store.installs";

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

    /// <summary>The panel as the page and its part write it: a path of this server leads on (the store) or back to try again.</summary>
    public static JobPanel Panel(InstallRow row) => new(Progress(row), "/store", "/store/" + Uri.EscapeDataString(row.App) + (row.Kind == "connect" ? "/connect" : "/install")) { StepPrefix = "store.stepname." };

    public static LiveRegion Region(InstallRow row) =>
        new(RegionName, PartAt + "?id=" + row.Id.ToString("D"), Stream, Panel(row));
}

/// <summary>The panel alone, asked by the live region when the poll says a job moved (and every 3 seconds by the panel's own script). The owner of the centre alone, the same read as the page.</summary>
[Part(InstallJob.PartAt, HubPermissions.Centre)]
public sealed class InstallPanelPart(ReadInstall read) : Part
{
    private InstallRow _row = null!;

    public override string? TitleKey => "store.job_title";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, c.QueryGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _row = result.Value.Row;
    }

    public override IComponent Define() => InstallJob.Panel(_row);
}
