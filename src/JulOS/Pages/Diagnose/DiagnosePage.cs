using System.Globalization;
using Base.Core;
using Base.Service;
using Base.Ui;
using JulOS.Backup;
using JulOS.Errors;
using JulOS.Hub;

namespace JulOS.Diagnose;

/// <summary>
/// The diagnose page (area "Diagnose, only for you" of the settings, the owner of the centre alone: another administrator and everybody else get a 403): the state of the whole install at a glance, with a repair
/// button where one exists. ONE read (<see cref="ReadDiagnose"/>: the links, the backup, the error groups), no outside call: Caddy's widget "Proxy status" is a frame of Caddy itself (decision 137) and the versions are a part of fixed height
/// (<see cref="DiagnoseVersionsPart"/>, SHELL-02); neither counts in the head. Only what has a real source is shown. "Back up now" is a post of the page itself and works without script.
/// </summary>
[Page(DiagnosePage.Address, HubPermissions.Centre, MaxBody = 4096)]
public sealed class DiagnosePage(ReadDiagnose read, RunBackup run, JulOS.Desktop.AboutMemory about, DeskFrames frames) : Page
{
    public const string Address = "/settings/diagnose", ErrorAt = "/settings/diagnose/errors";

    private const string RunForm = "diag-backup-run";

    private DiagnoseView _view = null!;
    private WidgetEntry? _caddy;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        // Caddy's live link stands for its tile here (the page is the owner's alone): its widgets, as the desk's memory read them from its about, when a window may frame its address
        if (_view.CaddyOrigin is { } caddy)
            _caddy = CaddyWidget(caddy, about.Entries([new AppEntry("caddy", "Caddy", "", caddy.TrimEnd('/') + "/")], frames.Origins(), c.Caller!.Language == "de" ? "de" : "en"));
    }

    /// <summary>Caddy's own widget "Proxy status" (its <c>/widgets/status</c>, else its first widget), from the widgets the desk knows (memory, no outside call); null when Caddy has no live link or tells none.</summary>
    public static WidgetEntry? CaddyWidget(string? origin, IReadOnlyList<WidgetEntry> entries)
    {
        if (origin is null) return null;
        var own = entries.Where(e => string.Equals(DeskFrames.OriginOf(e.Src), origin.TrimEnd('/'), StringComparison.OrdinalIgnoreCase)).ToList();
        return own.FirstOrDefault(e => e.Src.EndsWith("/widgets/status", StringComparison.Ordinal)) ?? own.FirstOrDefault();
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (form.Get(FormState.FormField) != RunForm) return PageResult.Redirect(Address);
        var done = await c.Run(run, default);
        return done.Ok ? PageResult.Redirect(Address, "backup.done") : PageResult.Again(done.Error!);
    }

    private static string N(int n) => n.ToString(CultureInfo.InvariantCulture);

    public override void Define(PageBody page)
    {
        page.Title("diagnose.title").Sub("diagnose.intro").Back(SettingsBack);
        page.Add(new ProblemNotice(Form.Problem));
        var v = _view;
        var s = v.Backup.Status;
        var errors = DiagnoseRules.Order(v.Errors, v.Now);

        // the lines that count in the head: the links, the three lines of the backup, every group of errors that is not fixed
        var links = DiagnoseRules.Order(v.Connections, v.Silent);
        var lines = new List<Health>();
        lines.AddRange(links.Select(l => DiagnoseRules.Connection(l.State)));
        var lastHealth = DiagnoseRules.LastBackup(v.Backup.Enabled, s.LastOk);
        var restoreHealth = DiagnoseRules.Restore(s.RestoreOk);
        var scheduleHealth = DiagnoseRules.Schedule(v.Backup.Enabled);
        var keyHealth = DiagnoseRules.RecoveryKey(v.KeyOpen);
        lines.AddRange([lastHealth, restoreHealth, scheduleHealth, keyHealth]);
        lines.AddRange(errors.Select(e => DiagnoseRules.HealthOf(DiagnoseRules.StateOf(e.Group.LastSeen, e.Group.Count, v.Now))));
        var tally = DiagnoseRules.Count(lines);

        page.Add(Head(tally, v.Now));
        page.Add(new El(Tag.Div, Proxy(_caddy), Connections(links), Backup(v, lastHealth, restoreHealth, scheduleHealth), VersionsSlot(), ErrorList(errors, v)).Class("diag"));
    }

    private static string SettingsBack => "/settings";

    // ---- the head ----

    private static IComponent Head(DiagnoseRules.Tally t, DateTimeOffset now)
    {
        var stand = new SayAtNow("diagnose.stand", now);
        if (t.Needs == 0) return new Notice("ok", new El(Tag.Strong, new T("diagnose.all_ok")), new Text(" "), new Muted(stand));
        var (badge, kind) = t.Fail > 0 ? ("diagnose.badge.broken", "danger") : ("diagnose.badge.attention", "warn");
        return new HeroCard(new El(Tag.Span, stand).Class("muted"),
            new NumberTrio(
                new TrioItem(new Text(N(t.Ok)), new T("diagnose.trio.ok")),
                new TrioItem(new Text(N(t.Warn)), new T("diagnose.trio.needs")),
                new TrioItem(new Text(N(t.Fail)), new T("diagnose.trio.broken"))))
        { Mark = new HeadMark(new Badge(badge, kind), new PluralText("diagnose.head", t.Needs)) };
    }

    // ---- the sections ----

    /// <summary>The domains and the certificates are Caddy's (decision 137): the page shows Caddy's own widget "Proxy status" as the desk does, at its wide size, or one quiet line while Caddy tells none. Not counted in the head.</summary>
    private IComponent Proxy(WidgetEntry? caddy) => caddy is null
        ? new Card("diagnose.proxy", new Muted("diagnose.proxy.none"))
        : new Card("diagnose.proxy", new WidgetFrame(caddy, WidgetSize.Wide, Address, frames.Origins()));

    private static IComponent VersionsSlot() => new Deferred(DiagnoseVersionsPart.Address, 360, 520);

    private static IComponent Connections(IReadOnlyList<(DiagConnection Link, LinkState State)> links)
    {
        if (links.Count == 0) return new Card("diagnose.conn", new EmptyState(Ic.Link, "diagnose.conn.none_title", "diagnose.conn.none_text"));
        return new Card("diagnose.conn", new RowList(links.Select(l =>
        {
            var (c, state) = l;
            IComponent sub = c.RevokedAt is { } cut ? new SayAtLine("diagnose.conn.cut", cut) : new SayAtLine("diagnose.conn.since", c.LinkedAt);
            var (badge, kind) = state switch
            {
                LinkState.Live => ("diagnose.conn.live", "ok"),
                LinkState.Silent => ("diagnose.conn.silent", "warn"),
                LinkState.Cut => ("diagnose.conn.gone", "warn"),
                _ => ("diagnose.conn.replaced", ""),
            };
            var buttons = new List<IComponent>();
            if (state == LinkState.Cut && c.StoreApp is not null)
                buttons.Add(new LinkButton("/store/" + Uri.EscapeDataString(c.StoreApp) + "/connect", "diagnose.conn.again", ButtonKind.Tonal) { IconName = Ic.Refresh });
            if (DiagnoseRules.Removable(state))
                buttons.Add(new LinkButton(DiagnoseRemovePage.For(c.Id), "diagnose.conn.remove", ButtonKind.Quiet) { IconName = Ic.Trash });
            IComponent? end = buttons.Count == 0 ? null : new El(Tag.Div, [.. buttons]).Class("row-end");
            return (IComponent)DiagRow.Of(Ic.Grid, new Text(c.Name), sub, badge, kind, end);
        })));
    }

    private IComponent Backup(DiagnoseView v, Health last, Health restore, Health schedule)
    {
        var b = v.Backup;
        var s = b.Status;
        IComponent lastSub = s.LastAt is { } at
            ? new El(Tag.Span, new When(at), s.LastBytes is { } bytes ? new Text(" · " + Size(bytes)) : new Text(""))
            : new T("diagnose.backup.never");
        if (s.LastOk == false) lastSub = new El(Tag.Span, new T("backup.err." + (s.LastError ?? "failed")), new Text(" · "), lastSub);
        var (lk, lkind) = last switch { Health.Ok => ("diagnose.badge.ok", "ok"), Health.Fail => ("diagnose.badge.failed", "danger"), Health.Warn => ("diagnose.badge.never", "warn"), _ => ("diagnose.badge.never", "") };
        // in the kit's "row-end" so the row wraps under the text on a narrow list like the others (the kit rule names a direct .btn or .row-end; a post button is a form around its button)
        var runNow = new El(Tag.Div, new PostButton(Address, "diagnose.backup.run") { Kind = ButtonKind.Tonal, IconName = Ic.Refresh, Fields = [(FormState.FormField, RunForm)] }).Class("row-end");

        IComponent nextSub = b.Next is { } next ? new When(next) : new T("diagnose.backup.off");
        IComponent restoreSub = s.RestoreAt is { } rat
            ? new El(Tag.Span, s.RestoreOk == true ? new T("diagnose.backup.restore_ok") : new T("backup.err." + (s.RestoreError ?? "failed")), new Text(" · "), new AgoText(rat))
            : new T("diagnose.backup.restore_never");
        var (rk, rkind) = restore switch { Health.Ok => ("diagnose.badge.ok", "ok"), Health.Fail => ("diagnose.badge.failed", "danger"), _ => ("diagnose.badge.never", "") };

        var key = v.KeyOpen
            ? DiagRow.Of(Ic.Key, new T("diagnose.backup.key"), new T("diagnose.backup.key_open"), "diagnose.badge.open", "warn", new LinkButton(JulOS.Backup.BackupPage.Address, "diagnose.backup.key_go", ButtonKind.Tonal))
            : DiagRow.Of(Ic.Key, new T("diagnose.backup.key"), new T("diagnose.backup.key_ok"), "diagnose.badge.ok", "ok");
        return new Card("diagnose.backup", new RowList(
            DiagRow.Of(Ic.Disk, new T("diagnose.backup.last"), lastSub, lk, lkind, runNow),
            DiagRow.Of(Ic.Clock, new T("diagnose.backup.next"), nextSub, schedule == Health.Ok ? "diagnose.badge.planned" : "diagnose.badge.off", schedule == Health.Ok ? "wait" : "warn"),
            DiagRow.Of(Ic.Refresh, new T("diagnose.backup.restore"), restoreSub, rk, rkind),
            key));
    }

    private static string Size(long bytes) => bytes switch
    {
        < 1024 => N((int)bytes) + " B",
        < 1024 * 1024 => (bytes / 1024.0).ToString("0.#", CultureInfo.InvariantCulture) + " KB",
        < 1024L * 1024 * 1024 => (bytes / 1024.0 / 1024).ToString("0.#", CultureInfo.InvariantCulture) + " MB",
        _ => (bytes / 1024.0 / 1024 / 1024).ToString("0.#", CultureInfo.InvariantCulture) + " GB",
    };

    private static IComponent ErrorList(IReadOnlyList<DiagErrorGroup> groups, DiagnoseView v)
    {
        var parts = new List<IComponent> { new BlockTitle(new T("diagnose.errors")) };
        if (groups.Count == 0) { parts.Add(new Card(null, new EmptyState(Ic.CheckCircle, "diagnose.errors.none_title", "diagnose.errors.none_text"))); return new El(Tag.Div, [.. parts]).Class("diag"); }
        foreach (var g in groups)
        {
            var state = DiagnoseRules.StateOf(g.Group.LastSeen, g.Group.Count, v.Now);
            var (key, kind) = state switch { ErrorState.New => ("diagnose.errors.new", "danger"), ErrorState.Rare => ("diagnose.errors.rare", "warn"), _ => ("diagnose.errors.fixed", "ok") };
            var href = ErrorAt + "/" + g.AppId.ToString("D") + "/" + g.Group.Fingerprint;
            var sub = new El(Tag.Span, new PluralText("diagnose.errors.times", (int)Math.Min(g.Group.Count, int.MaxValue)), new Text(" · "), new T("diagnose.errors.first"), new Text(" "), new When(g.Group.FirstSeen, true), new Text(" · "), new T("diagnose.errors.last"), new Text(" "), new When(g.Group.LastSeen, true));
            parts.Add(new Card(null, new RowList(new ListRow(null, new Text(g.AppName + " · " + TitleOf(g.Group)), sub, new Badge(key, kind)) { Href = href })));
        }
        if (v.ErrorsTotal > groups.Count) parts.Add(new Muted(new Say("diagnose.more", ("n", N(v.ErrorsTotal - groups.Count)))));
        return new El(Tag.Div, [.. parts]).Class("diag");
    }

    /// <summary>What the owner reads first of a group: the type, or for a status the code and the path (a text the app sent, always shown as text, SEC-05).</summary>
    internal static string TitleOf(ErrorGroup g) => g.Kind == "status" && g.Status is { } st ? (g.Path is null ? N(st) : N(st) + " " + g.Path) : g.Type;
}

/// <summary>A text with the day and the clock time of a moment in it (<c>{when}</c>).</summary>
internal sealed class SayAtLine(string key, DateTimeOffset at) : IComponent
{
    public void Write(ref Html h) { h.T(key); h.Text(" "); new When(at, true).Write(ref h); }
}

internal sealed class SayAtNow(string key, DateTimeOffset at) : IComponent
{
    public void Write(ref Html h) { h.T(key); h.Text(" "); new When(at, true).Write(ref h); }
}

internal sealed class AgoText(DateTimeOffset at) : IComponent
{
    public void Write(ref Html h) => h.Ago(at);
}

/// <summary>A text by key with a count: <c>key.one</c> for 1, else <c>key.other</c>, <c>{n}</c> in it.</summary>
internal sealed class PluralText(string key, int n) : IComponent
{
    public void Write(ref Html h) => h.Plural(key, n);
}

/// <summary>What stands before the stand-line of the head: the badge and, as a line of its own over the numbers, the sentence of the head (the owner's mockup); both are items of the head's row, the stand-line is the third.</summary>
internal sealed class HeadMark(IComponent badge, IComponent sentence) : IComponent
{
    public void Write(ref Html h)
    {
        badge.Write(ref h);
        h.Open(Tag.Span); h.Class("diag-title"u8); sentence.Write(ref h); h.Close(Tag.Span);
    }
}
