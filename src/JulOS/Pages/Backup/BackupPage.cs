using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using JulOS.Hub;

namespace JulOS.Backup;

/// <summary>
/// The backup (docs/BACKUP.md, step 9a, decisions 70 to 79): what the last runs said (the daily backup, the second target, the weekly restore test), the dumps in the folder with their checksums, "Back up now", the settings (on, time, days kept, the second target), the plain copy of the
/// key (WEAK, said so) and the recovery key (make, shown once, confirm). The owner of the centre alone: another administrator and everybody else get a 403 (decision 70). ONE service call to read; every form is the page's own post, told apart by the id of the form (<c>_form</c>). It works without script.
/// A dangerous step (the plain copy, a new recovery key, its confirmation) asks "Really?" on the same page and the press runs it (AUTH-15, decision 762).
/// </summary>
[Page(BackupPage.Address, HubPermissions.Centre, MaxBody = 8192)]
public sealed class BackupPage(ReadBackup read, SaveBackupSettings save, ForgetKeyCopy forget, RunBackup run, SetKeyCopy keyCopy, NewRecoveryKey newKey, ConfirmRecoveryKey confirm, SyncBackupKeys syncKeys) : Page
{
    public const string Address = "/settings/backup";

    private BackupView _view = new(BackupConfig.Default, BackupStatusRow.Empty, new("none", null, null, false), [], BackupPaths.For("data").Dir);
    private RecoveryKeyShown? _shown;

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => bytes.ToString(CultureInfo.InvariantCulture) + " B",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " KB",
        < 1024L * 1024 * 1024 => (bytes / 1024.0 / 1024).ToString("0.#", CultureInfo.InvariantCulture) + " MB",
        _ => (bytes / 1024.0 / 1024 / 1024).ToString("0.#", CultureInfo.InvariantCulture) + " GB",
    };

    // ---- the lines of the status ----

    /// <summary>A status line: the badge, then the time and what belongs to it, or the code of the failure in words with its detail.</summary>
    private sealed class Line(bool? ok, DateTimeOffset? at, string? error, string? detail, string doneKey, string? extra = null, string? lastGoodKey = null, DateTimeOffset? lastGood = null, (string Key, string Count)? extraT = null) : IComponent
    {
        public void Write(ref Html h)
        {
            if (ok is null) { Badge.Write(ref h, "backup.state.never", ""); return; }
            if (ok == true)
            {
                Badge.Write(ref h, doneKey, "ok");
                if (at is { } t) { h.Text(" "); h.Moment(t); }
                if (extra is not null) { h.Text(" · "); h.Text(extra); }
                if (extraT is { } e) { h.Text(" · "); h.T(e.Key, ("count", e.Count)); }
                return;
            }
            Badge.Write(ref h, "backup.state.failed", "danger");
            h.Text(" ");
            h.T("backup.err." + (error ?? "failed"));
            if (!string.IsNullOrEmpty(detail)) { h.Open(Tag.Span); h.Class("muted"u8); h.Text(" (" + detail + ")"); h.Close(Tag.Span); }
            if (lastGood is { } g && lastGoodKey is not null) { h.Open(Tag.Div); h.Class("muted"u8); h.T(lastGoodKey); h.Text(" "); h.Moment(g); h.Close(Tag.Div); }
        }
    }

    private static readonly Column<DumpView>[] Dumps =
    [
        new("backup.col.name", static (ref Html h, DumpView d) => h.Text(d.Name)) { Wrap = true },
        new("backup.col.when", static (ref Html h, DumpView d) => h.Moment(d.When)) { From = ColumnFrom.M, PhoneHide = true },
        new("backup.col.size", static (ref Html h, DumpView d) => h.Text(Size(d.Bytes))),
        new("backup.col.checksum", static (ref Html h, DumpView d) => Badge.Write(ref h, "backup.checksum." + d.Checksum, d.Checksum == "ok" ? "ok" : d.Checksum == "bad" ? "danger" : d.Checksum == "recorded" ? "" : "wait")),
    ];

    /// <summary>
    /// Saves the settings and, when the second folder was changed, takes the plain key away from the folder that was left (the one sequence of this page and of the step "backup" of the guided setup, C-14). Null when it all went through, else the refusal to show.
    /// </summary>
    internal static async ValueTask<Error?> SaveSettingsAsync(PageContext c, SaveBackupSettings save, ForgetKeyCopy forget, BackupSettingsInput input)
    {
        var done = await c.Run(save, input);
        if (!done.Ok) return done.Error;
        if (done.Value.LeftTarget is not null)
        {
            var left = await c.Run(forget, new ForgetInput(done.Value.LeftTarget));          // the settings are stored: the plain key of the folder that was left is taken away
            if (!left.Ok) return left.Error;          // not reached: said at once, the owner takes it away by hand
        }
        return null;
    }

    // ---- the page ----

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        switch (form.Get(FormState.FormField))
        {
            case "backup-settings":
            {
                var failed = await SaveSettingsAsync(c, save, forget, new BackupSettingsInput(form.Get("enabled") == "1", form.Get("time"), form.Get("keep_days"), form.Get("copy_path")));
                return failed is null ? PageResult.Redirect(Address, "backup.saved") : PageResult.Again(failed);
            }
            case "backup-run":
            {
                var done = await c.Run(run, default);
                return done.Ok ? PageResult.Redirect(Address, "backup.done") : PageResult.Again(done.Error!);
            }
            case "backup-keycopy":
            {
                var done = await c.Run(keyCopy, new KeyCopyInput(form.Get("on") == "1"));
                if (!done.Ok) return PageResult.Again(done.Error!);
                await c.Run(syncKeys, default);          // the plain copy is taken away (or put in place) at once; a failure shows in the next run's status
                return PageResult.Redirect(Address, "backup.saved");
            }
            case "backup-key-new":
            {
                var done = await c.Run(newKey, default);
                if (!done.Ok) return PageResult.Again(done.Error!);
                _shown = done.Value;
                return PageResult.Render();          // the key is shown here, once: it is the answer to the post and never the answer to a visit
            }
            case "backup-key-confirm":
            {
                var done = await c.Run(confirm, new ConfirmKeyInput(form.Get("pending")));
                if (!done.Ok) return PageResult.Again(done.Error!);
                await c.Run(syncKeys, default);
                return PageResult.Redirect(Address, "backup.key_confirmed");
            }
            default: return PageResult.Redirect(Address);
        }
    }

    public override void Define(PageBody page)
    {
        page.Title("backup.title").Sub("backup.intro").Layout("columns");
        if (_shown is { } shown)
        {
            page.AddDialog(new DialogCard("backup.key_made_title", Address,
                [
                    new Notice("warn", new T("backup.key_once")),
                    new ShownOnceBox([shown.Text], "julos-recovery-key.txt", $"JulOS recovery key\n{shown.CreatedAt.ToString("yyyy-MM-dd", CultureInfo.InvariantCulture)}\n\n{shown.Text}\n"),
                    new Muted("backup.key_made_text"),
                    new Form(Address, new HiddenField("pending", RecoveryStore.Token(shown.CreatedAt))) { Id = "backup-key-confirm", Layout = "" },
                ],
                [], [new LinkButton(Address, "backup.key_later", ButtonKind.Quiet) { IconName = Ic.X }, new Button("backup.key_saved") { FormId = "backup-key-confirm", IconName = Ic.Check }]));
            return;
        }
        var s = _view.Status;
        page.Add(new ProblemNotice(Form.Problem));
        page.Add(new Notice("info", new Say("backup.same_disk", ("dir", _view.Dir))));

        // what the last runs said
        page.Add(new Card("backup.status",
            new Facts(
                ("backup.status.last", new Line(s.LastOk, s.LastAt, s.LastError, s.LastDetail, "backup.state.ok", s.LastFile is null ? null : s.LastFile + " · " + Size(s.LastBytes ?? 0), "backup.last_good", s.LastAt)),
                ("backup.status.copy", _view.Config.CopyPath is null ? new T("backup.state.off") : new Line(s.CopyOk, s.CopyAt, s.CopyError, s.CopyDetail, "backup.state.ok", null, "backup.last_good", s.CopyAt)),
                ("backup.status.restore", new Line(s.RestoreOk, s.RestoreAt, s.RestoreError, s.RestoreDetail, "backup.state.ok", extraT: s.RestoreRows is { } rows ? ("backup.rows", rows.ToString(CultureInfo.InvariantCulture)) : null))),
            new El(Tag.Div, new PostButton(Address, "backup.run") { Kind = ButtonKind.Primary, Mini = false, IconName = Ic.Refresh, Fields = [(FormState.FormField, "backup-run")] }).Class("cluster")));

        // the settings
        const string settingsId = "backup-settings";
        var c = _view.Config;
        page.Add(new Card("backup.settings",
            new Form(Address,
                new FormSwitch("enabled", "backup.enabled", Form, c.Enabled, "backup.enabled_hint"),
                new FormControl("time", "backup.time", Form, ControlKind.Time, start: BackupRules.FormatTime(c.Time)).Hint("backup.time_hint"),
                new FormControl("keep_days", "backup.keep_days", Form, ControlKind.Number, 3, c.KeepDays.ToString(CultureInfo.InvariantCulture)).Range("1", "90").Hint("backup.keep_days_hint"),
                new FormControl("copy_path", "backup.copy_path", Form, maxLength: 300, start: c.CopyPath ?? "").Hint("backup.copy_path_hint").Hints("off").Raw(),
                new El(Tag.Div, new Button("common.save") { FormId = settingsId, IconName = Ic.Check }).Class("cluster")) { Id = settingsId }));

        // the key: the plain copy and the recovery key
        page.Add(new Card("backup.key",
            new Muted("backup.key_text"),
            new Form(Address,
                new Notice("warn", new T("backup.keycopy_weak")),
                new FormSwitch("on", "backup.keycopy", Form, c.KeyCopy, "backup.keycopy_hint"),
                new El(Tag.Div, new Button("common.save") { FormId = "backup-keycopy", IconName = Ic.Check }).Class("cluster")) { Id = "backup-keycopy" },
            RecoveryCard()));

        // the dumps
        page.Add(new Card("backup.dumps", new Table<DumpView>(_view.Dumps, Dumps, "backup.dumps_empty") { LabelKey = "backup.dumps" }) { Flush = true });
    }

    /// <summary>The recovery key: what it is, in which state it is, and the buttons that make or confirm one.</summary>
    private IComponent RecoveryCard()
    {
        var r = _view.Recovery;
        var buttons = new List<IComponent>();
        IComponent state;
        switch (r.State)
        {
            case "confirmed":
                state = new Notice("info", new SayAt("backup.recovery_confirmed", "date", r.ConfirmedAt ?? default));
                buttons.Add(Make("backup.recovery_new_again", ButtonKind.Outline));
                break;
            case "pending":
                state = new Notice("warn", new SayAt(r.Replacing ? "backup.recovery_pending_old" : "backup.recovery_pending", "date", r.CreatedAt ?? default));
                buttons.Add(new PostButton(Address, "backup.key_saved") { Kind = ButtonKind.Primary, Mini = false, IconName = Ic.Check, Fields = [(FormState.FormField, "backup-key-confirm"), ("pending", RecoveryStore.Token(r.CreatedAt ?? default))] });
                buttons.Add(Make("backup.recovery_new_again", ButtonKind.Outline));
                break;
            default:
                state = new Notice("info", new T("backup.recovery_none"));
                buttons.Add(Make("backup.recovery_new", ButtonKind.Primary));
                break;
        }
        return new El(Tag.Div, new El(Tag.H3, new T("backup.recovery")).Class("ct"), new Muted("backup.recovery_text"), state, new El(Tag.Div, [.. buttons]).Class("cluster")).Class("stack");
    }

    private static PostButton Make(string key, ButtonKind kind) => new(Address, key) { Kind = kind, Mini = false, IconName = Ic.Key, Fields = [(FormState.FormField, "backup-key-new")] };
}
