using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>
/// The progress of one install, reinstall or uninstall (decision 37: the docker app does the work and shows it; this page shows what the store kept of the job, which the worker of the store renews every few seconds): the steps with their state, the outcome and the address, the
/// warnings, and, when the job waits for a person at the docker app (the exceptions of the app, the address), the link that leads there (JulOS never answers it: the docker app's door carries no yes). Without script the page is the state at the visit and a reload shows the next. The
/// owner of the centre alone; one service call.
/// </summary>
[Page("/store/installs/{id:guid}", HubPermissions.Centre)]
public sealed class InstallProgressPage(ReadInstall read) : Page
{
    private InstallDetail _view = null!;

    private static readonly Column<DockerStep>[] Steps =
    [
        new("store.col.step", static (ref Html h, DockerStep s) => StepName(ref h, s.Key)),
        new("store.col.state", static (ref Html h, DockerStep s) => Badge.Write(ref h, "store.step." + s.State, s.State switch { "done" => "ok", "failed" => "danger", "run" => "wait", _ => "" })),
        new("store.col.detail", static (ref Html h, DockerStep s) => Detail(ref h, s.Detail)) { From = ColumnFrom.M, PhoneHide = true, Wrap = true },
    ];

    /// <summary>The steps the contract names have a word of ours; any other is shown as the docker app calls it (a name of a step, not a text).</summary>
    private static void StepName(ref Html h, string key)
    {
        if (key is "catalog" or "stack" or "start" or "address" or "link" or "database" or "health" or "stop" or "remove" or "uninstall" or "restart") h.T("store.stepname." + key);
        else h.Text(key);
    }

    /// <summary>The detail of a step is shown only as one of the fixed codes of the docker app, in our words (I18N-01: a text of an outside server never reaches a page); any other detail is left out.</summary>
    private static void Detail(ref Html h, string? detail)
    {
        if (detail is not null && StoreRules.KnownCodes.Contains(detail)) h.T("err.store." + detail);
    }

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override void Define(PageBody page)
    {
        var row = _view.Row;
        page.Title("store.job_title");
        page.Add(new El(Tag.P, new Say("store.job_sub." + row.Kind, ("app", row.Label))).Class("page-sub"));
        page.Action(new LinkButton("/store", "approvals.back", ButtonKind.Outline) { IconName = Ic.Left });
        if (row.State == "running" && _view.AnswerUrl is { } answer)
            page.Add(new Notice("warn", new T("store.asks." + (row.Question == "address" ? "address" : "exceptions")), new Text(" "), new LinkButton(answer, "store.answer", ButtonKind.Primary) { IconName = Ic.External, NewTab = true }));
        else if (row.State == "running") page.Add(new Notice("info", new T("store.running_text")));
        else if (row.State == "done" && row.Kind == "uninstall" && row.Outcome == "data_left") page.Add(new Notice("warn", new Say("store.done.data_left", ("kept", string.Join(", ", row.Kept ?? [])))));          // text, never markup (SEC-05)
        else if (row.State == "done") page.Add(new Notice("ok", new T(row.Kind == "uninstall" ? "store.done.removed" : "store.done." + (StoreRules.Succeeded(row.Outcome) ? row.Outcome : "ok"))));
        else if (row.Outcome is "host_taken") page.Add(new Notice("danger", new Say("store.failed.host_taken", ("host", row.Host ?? ""))));
        else page.Add(new Notice("danger", new T("store.failed." + (row.Outcome is "lost" or "timeout" or "not_confirmed" or "link_no_place" ? row.Outcome : row.Kind == "install" ? "other" : "other." + row.Kind))));

        var facts = new List<(string, IComponent)> { ("store.col.what", new T("store.kind." + row.Kind)), ("store.col.state", new Badge("store.job." + row.State, row.State == "done" ? "ok" : row.State == "failed" ? "danger" : "wait")) };
        if (row.Host is { } host) facts.Add(("store.host", new Text(host)));
        if (row.Reach is { } reach) facts.Add(("store.reach", new T(reach == StoreRules.Internet ? "store.reach.internet" : "store.reach.home")));
        if (row.Address is { } address)
        {
            facts.Add(("store.address", new Text(address)));
            if (StoreRules.AddressWord(row.AddressState) is { } word) facts.Add(("store.address_state", new T("store.addrstate." + word)));          // a known state in our words, any other left out
        }
        if (row.Kind is "install" or "connect" && row.State == "done") facts.Add(("store.link", new T(_view.Linked ? "store.link.live" : "store.link.waiting")));
        facts.Add(("store.col.when", new Moment(row.StartedAt)));
        page.Add(InstallJob.Region(row));          // the live progress on top (decision 679); the facts and the steps below stay as they were
        page.Add(new Card("store.job", new Facts([.. facts])));
        if (row.Rights is { Count: > 0 } rights) page.Add(StoreConfirm.Rights(rights, "store.rights_given", "store.rights_given_hint"));
        page.Add(new Card("store.steps", new Table<DockerStep>(row.Steps, Steps, "store.steps_empty") { LabelKey = "store.steps" }) { Flush = true });
        if (row.Warnings.Count > 0) page.Add(new Card("store.warnings", new El(Tag.P, new Say("store.warnings_count", ("count", row.Warnings.Count.ToString(System.Globalization.CultureInfo.InvariantCulture))))));          // the words are the docker app's own: read there (I18N-01)
    }
}
