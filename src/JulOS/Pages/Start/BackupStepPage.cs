using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using JulOS.Backup;
using JulOS.Hub;
using JulOS.Setup;

namespace JulOS.Start;

/// <summary>
/// The step "backup" of the guided setup, optional (decision 135): the folder for a second copy and the recovery key, from the services of the backup page (C-14): <see cref="SaveBackupSettings"/> for the folder, <see cref="NewRecoveryKey"/> for the key, shown ONCE as the answer to the
/// post with the base's box (copy and download), and <see cref="ConfirmRecoveryKey"/> when the owner says "I have kept the key". Both keys are critical steps: the button of the form is the confirmation, and the page says in words what it does (AUTH-15). A key that was shown and not
/// confirmed counts for nothing and the step offers a new one. The step is done when the recovery key is confirmed. The owner alone; "Später" is the frame's own skip.
/// </summary>
// Budget: the read is one call; a post saves the folder (two calls) and makes the key
[Budget(Calls = 3, Trips = 12)]
[Page(Address, HubPermissions.Centre, MaxBody = 4096)]
public sealed class BackupStepPage(ReadBackup read, SaveBackupSettings save, ForgetKeyCopy forget, NewRecoveryKey newKey, ConfirmRecoveryKey confirm) : Page
{
    public const string Address = "/start/backup";
    private const string Key = SetupSteps.Backup;

    private BackupView? _view;
    private RecoveryKeyShown? _shown;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    private static Error Wrong(string field, string code) => new(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string> { [field] = code });

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        switch (form.Get("do"))
        {
            case "go": return PageResult.Redirect(SetupFrame.AfterStep(Key));
            case "confirm":
            {
                // the key was shown once and is gone from the page: without the tick nothing is confirmed, and the page says so; the owner makes another
                if (form.Get("saved") != "1") return PageResult.Redirect(StartParts.Own(Key), "start.backup.not_confirmed");
                var done = await c.Run(confirm, new ConfirmKeyInput(form.Get("pending")));
                return done.Ok ? PageResult.Redirect(SetupFrame.AfterStep(Key)) : PageResult.Again(done.Error!);
            }
            default:
            {
                var now = await c.Run(read, default);
                if (!now.Ok) return PageResult.Fail(now.Error!);
                var config = now.Value.Config;
                var folder = form.Get("copy_path").Trim();
                if (!BackupRules.SamePath(config.CopyPath, folder.Length == 0 ? null : folder))
                {
                    var failed = await BackupPage.SaveSettingsAsync(c, save, forget, new BackupSettingsInput(config.Enabled, BackupRules.FormatTime(config.Time), config.KeepDays.ToString(System.Globalization.CultureInfo.InvariantCulture), folder));
                    if (failed is not null) return PageResult.Again(failed);
                }
                var made = await c.Run(newKey, default);
                if (!made.Ok) return PageResult.Again(made.Error!);
                _shown = made.Value;
                _view = now.Value;
                return PageResult.Render();          // the key is shown here, once: it is the answer to the post and never the answer to a visit
            }
        }
    }

    public override void Define(PageBody page)
    {
        StartParts.Head(page, "start.backup.title", "start.backup.sub");
        var action = Address + "?" + SetupFrame.Param + "=" + Key;
        if (_shown is { } shown)
        {
            page.Add(new Card(null, new Form(action,
                new ProblemNotice(Form.Problem),
                StartParts.Key(Key),
                new HiddenField("do", "confirm"),
                new HiddenField("pending", RecoveryStore.Token(shown.CreatedAt)),
                new El(Tag.H3, new T("start.backup.key_title")).Class("ct"),
                new ShownOnceBox([shown.Text], "julos-recovery-key.txt", $"JulOS recovery key\n{shown.CreatedAt.ToString("yyyy-MM-dd", System.Globalization.CultureInfo.InvariantCulture)}\n\n{shown.Text}\n"),
                new El(Tag.P, new T("start.backup.key_text")).Class("muted"),
                new FormCheck("saved", "start.backup.saved", Form),
                new El(Tag.P, new T("stepup.for." + ConfirmRecoveryKey.Purpose)).Class("field-hint"),
                StartParts.End(Key, new Button("start.next", ButtonKind.Primary) { IconName = Ic.Right }, true)) { Confirms = ConfirmRecoveryKey.Purpose, Id = "start-backup-confirm" }));
            return;
        }
        var view = _view!;
        var confirmed = view.Recovery.State == "confirmed";
        List<IComponent> body = [new ProblemNotice(Form.Problem), StartParts.Key(Key)];
        if (confirmed)
        {
            body.Add(new Notice("ok", new SayAt("start.backup.confirmed", "date", view.Recovery.ConfirmedAt ?? default)));
            body.Add(StartParts.End(Key, new Button("start.next", ButtonKind.Primary) { IconName = Ic.Right, Name = "do", Value = "go" }, false));
            page.Add(new Card(null, new Form(action, [.. body]) { Id = "start-backup" }));
            return;
        }
        if (view.Recovery.State == "pending") body.Add(new Notice("warn", new T("start.backup.pending")));
        body.Add(new El(Tag.P, new T("start.backup.folder_text")).Class("muted"));
        body.Add(new FormControl("copy_path", "backup.copy_path", Form, maxLength: 300, start: view.Config.CopyPath ?? "").Hint("backup.copy_path_hint").Hints("off").Raw());
        body.Add(new El(Tag.P, new T("stepup.for." + NewRecoveryKey.Purpose)).Class("field-hint"));
        body.Add(StartParts.End(Key, new Button(view.Recovery.State == "pending" ? "start.backup.make_again" : "start.backup.make", ButtonKind.Primary), true));
        page.Add(new Card(null, new Form(action, [.. body]) { Confirms = NewRecoveryKey.Purpose, Id = "start-backup" }));
    }
}
