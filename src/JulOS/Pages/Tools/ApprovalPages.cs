using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Tools;

/// <summary>A moment as the person reads it, in their own zone (the writer knows it).</summary>
internal sealed class Moment(DateTimeOffset at) : IComponent
{
    public void Write(ref Html h) => h.Text(h.When(at));
}

/// <summary>
/// "KI-Freigaben" (step 4, moved from the dialog of the old JulOS): what AI assistants and agents want to do in the apps and wait for the person's yes. The open requests first, then the finished ones; a link to the permissions for a chat and to the accesses. For every person
/// who is signed in; each sees their own requests only. One service call, one batch (PERF-01). No value of a call is shown here: the sheet of one request shows it.
/// </summary>
[Page("/approvals", Permissions.Session)]
public sealed class ApprovalsPage(ReadApprovals read) : Page
{
    private ApprovalList _list = new([], [], 0);

    private static readonly Column<Approval>[] Columns =
    [
        new("approvals.col.tool", static (ref Html h, Approval a) => ToolCell(ref h, a)) { Link = static (ref Html h, Approval a) => h.SetUrl(Attr.Href, "/approvals/", a.Id), Wrap = true },
        new("approvals.col.client", static (ref Html h, Approval a) => h.Text(SheetText.Show(a.Client))) { From = ColumnFrom.M },
        new("approvals.col.app", static (ref Html h, Approval a) => h.Text(a.App)) { From = ColumnFrom.M },
        new("approvals.col.state", static (ref Html h, Approval a) => Badge.Write(ref h, "approvals.state." + a.State, StateKind(a))),
        new("approvals.col.when", static (ref Html h, Approval a) => h.Text(h.When(a.CreatedAt))) { From = ColumnFrom.L, PhoneHide = true },
    ];

    /// <summary>The title the AI app gave (its word, not checked) and, next to it, the raw tool name, which is what really runs.</summary>
    private static void ToolCell(ref Html h, Approval a)
    {
        if (SheetText.Show(a.Title) is { Length: > 0 } title) { h.Text(title); h.Text(" "); }
        h.Open(Tag.Code);
        h.Text(a.Tool);
        h.Close(Tag.Code);
    }

    internal static string StateKind(Approval a) => a.State switch { "waiting" => "wait", "approved" or "used" => "ok", "denied" => "danger", _ => "" };

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _list = result.Value;
    }

    public override void Define(PageBody page)
    {
        page.Title("approvals.title").Sub("approvals.intro")
            .Action(new LinkButton("/approvals/chats", "approvals.chats_link", ButtonKind.Outline) { IconName = Ic.Bot })
            .Action(new LinkButton("/approvals/clients", "approvals.clients_link", ButtonKind.Outline) { IconName = Ic.Shield });
        if (_list.ChatGrants > 0) page.Add(new Notice("info", new Say("approvals.chats_running", ("count", _list.ChatGrants.ToString(System.Globalization.CultureInfo.InvariantCulture)))));
        page.Add(new Card("approvals.open",
            new Table<Approval>(_list.Open, Columns, "approvals.open_empty") { LabelKey = "approvals.open", Empty = new EmptyState(Ic.Bot, "approvals.open_empty", "approvals.open_empty_text") }) { Flush = true });
        page.Add(new Card("approvals.recent", new Table<Approval>(_list.Recent, Columns, "approvals.recent_empty") { LabelKey = "approvals.recent" }) { Flush = true });
    }
}

/// <summary>
/// One request: what the AI wants to do, the values exactly as they will be sent, and the buttons. Not dangerous: "Nur dieses Mal", "Für diesen Chat" (only when the request carries a chat, decision 22) and "Ablehnen". Dangerous: one button "Erlauben" (no second factor: the press is the confirmation, decision 575 of the base) and "Ablehnen", never a chat button; only a dangerous tool the list of <see cref="ToolRules.SessionGrantable"/> names has the two choices "Nur dieses Mal" and "Für diese Sitzung" (decision 121). "Ablehnen und stoppen" also puts the client back to read in this app. Every button carries the fingerprint of the values the person saw: if they changed meanwhile the service refuses (<c>tool.fingerprint</c>).
/// </summary>
[Page("/approvals/{id:guid}", Permissions.Session, MaxBody = 4096)]
public sealed class ApprovalPage(ReadApprovalSheet read, ApproveToolCall once, ApproveToolCallForChat forChat, ApproveToolForSession forSession, DenyToolCall deny) : Page
{
    private ApprovalSheet _sheet = default!;

    private static Guid IdOf(PageContext c) => c.RouteGuid("id") ?? Guid.Empty;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, IdOf(c));
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _sheet = result.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var choice = new ApprovalChoice(IdOf(c), form.Get("fingerprint"), form.Get("do") == "stop");
        switch (form.Get("do"))
        {
            case "deny" or "stop":
                var denied = await c.Run(deny, choice);
                return denied.Ok ? PageResult.Redirect("/approvals", "approvals.denied") : PageResult.Again(denied.Error!);
            case "chat":
                var chat = await c.Run(forChat, choice);
                return chat.Ok ? PageResult.Redirect("/approvals", "approvals.allowed_chat") : PageResult.Again(chat.Error!);
            case "session":
                var session = await c.Run(forSession, choice);
                return session.Ok ? PageResult.Redirect("/approvals", "approvals.allowed_session") : PageResult.Again(session.Error!);
            case "once":
                var allowed = await c.Run(once, choice);
                return allowed.Ok ? PageResult.Redirect("/approvals", "approvals.allowed") : PageResult.Again(allowed.Error!);
            default:
                return PageResult.Again(ToolErrors.Field("do", "tool.do"));
        }
    }

    private static void AddBlock(PageBody page, string titleKey, string? noteKey, string cleaned, int limit)
    {
        var (shown, hidden) = SheetText.Cut(cleaned, limit);
        var parts = new List<IComponent>();
        if (noteKey is not null) parts.Add(new Muted(noteKey));
        parts.Add(new El(Tag.Pre, new Text(hidden == 0 ? shown : shown + SheetText.Mark(hidden))).Class("cat-code"));
        page.Add(new Card(titleKey, [.. parts]));
        if (hidden > 0) page.Add(new FoldCard("approvals.show_all", new El(Tag.Pre, new Text(cleaned)).Class("cat-code")));
    }

    public override void Define(PageBody page)
    {
        var a = _sheet.Approval;
        page.Title("approvals.sheet_title");
        var open = a.State == "waiting";
        var approved = a.State == "approved";          // allowed, not used yet: it can still be denied
        var facts = new List<(string, IComponent)>
        {
            ("approvals.col.client", new Text(SheetText.Show(a.Client))),
            ("approvals.col.app", new Text(a.App)),
            ("approvals.tool", new El(Tag.Code, new Text(a.Tool))),
            ("approvals.danger", new Badge("approvals.danger." + a.Danger, a.Danger == "dangerous" ? "danger" : "")),
            ("approvals.col.state", new Badge("approvals.state." + a.State, ApprovalsPage.StateKind(a))),
            ("approvals.col.when", new Moment(a.CreatedAt)),
        };
        if (a.UsableUntil is { } until && approved) facts.Add(("approvals.usable_until", new Moment(until)));
        if (a.ResultCode is { Length: > 0 } code) facts.Add(("approvals.result", new El(Tag.Code, new Text(SheetText.Show(code, 64)))));          // how it ended, as the app said it or as JulOS ended it
        var cards = new List<IComponent> { new El(Tag.P, new El(Tag.Strong, new Text(SheetText.Show(a.Title ?? a.Tool)))), new Facts([.. facts]) };
        if (_sheet.Reason is { Length: > 0 } reason) cards.Add(new Notice("info", new El(Tag.Strong, new T("approvals.reason_from")), new Text(" " + SheetText.Show(reason))));          // where the wish came from ("read from: Mail"): seen before the buttons, decision 147
        // an agent (an outside program) may have read text from outside, such as a web page or a mail, and be led by it; the AI app's own assistant is not told so
        if (_sheet.Kind == ClientKind.Agent && (open || approved)) cards.Add(new Muted("approvals.outside_note"));
        if (a.Gone && (open || approved)) cards.Add(new Notice("info", new T("approvals.gone_note")));
        page.Add(new Card("approvals.what", [.. cards]));
        // what the AI app sent is shown cleaned of zero-width and bidi marks and of runs of white space, and cut with a visible mark; the whole cleaned text is one tap away (TOOLS-02). The fingerprint of the buttons is made of the real bytes.
        if (SheetText.Clean(_sheet.Preview) is { Length: > 0 } preview) AddBlock(page, "approvals.preview", null, preview, SheetText.PreviewLimit);
        if (_sheet.Values is { } values) AddBlock(page, "approvals.values", "approvals.values_text", SheetText.Clean(values), SheetText.ValueLimit);
        if (!open && !approved)
        {
            page.Add(new Notice("info", new T("approvals.not_waiting")));
            page.Action(new LinkButton("/approvals", "approvals.back", ButtonKind.Outline) { IconName = Ic.Left });
            return;
        }
        const string id = "decision";
        var buttons = new List<IComponent>();
        if (approved)
        {
            // allowed already: only taking it back is left (the service denies an approved request that was not used)
            page.Add(new Card("approvals.decide", new Muted("approvals.approved_text"),
                new Form($"/approvals/{a.Id}", [new HiddenField("fingerprint", _sheet.Fingerprint), new ProblemNotice(Form.Problem),
                    new El(Tag.Div, new Button("approvals.deny", ButtonKind.Outline) { Name = "do", Value = "deny", IconName = Ic.X }, new Button("approvals.deny_stop", ButtonKind.Quiet) { Name = "do", Value = "stop", IconName = Ic.Lock }).Class("cluster")]) { Id = id }));
            return;
        }
        if (a.Danger == "dangerous")
        {
            if (_sheet.CanSession)
            {
                // a dangerous tool the app marks as session-grantable (decision 121): the same kit buttons as a routine request, two choices
                buttons.Add(new Button("approvals.allow_once", ButtonKind.Danger) { Name = "do", Value = "once", IconName = Ic.Check });
                buttons.Add(new Button("approvals.allow_session", ButtonKind.Tonal) { Name = "do", Value = "session", IconName = Ic.Bot });
                buttons.Add(new Muted("approvals.session_text"));
            }
            else buttons.Add(new Button("approvals.allow_dangerous", ButtonKind.Danger) { Name = "do", Value = "once", IconName = Ic.Check });
        }
        else
        {
            buttons.Add(new Button("approvals.allow_once", ButtonKind.Primary) { Name = "do", Value = "once", IconName = Ic.Check });
            if (_sheet.CanChat)
            {
                buttons.Add(new Button("approvals.allow_chat", ButtonKind.Tonal) { Name = "do", Value = "chat", IconName = Ic.Bot });
                buttons.Add(new Muted("approvals.chat_text"));
            }
        }
        buttons.Add(new Button("approvals.deny", ButtonKind.Outline) { Name = "do", Value = "deny", IconName = Ic.X });
        buttons.Add(new Button("approvals.deny_stop", ButtonKind.Quiet) { Name = "do", Value = "stop", IconName = Ic.Lock });
        page.Add(new Card("approvals.decide", a.Danger == "dangerous" ? new Notice("warn", new T(_sheet.CanSession ? "approvals.dangerous_session_text" : "approvals.dangerous_text")) : new Muted("approvals.decide_text"), new Form($"/approvals/{a.Id}", [new HiddenField("fingerprint", _sheet.Fingerprint), new ProblemNotice(Form.Problem), new El(Tag.Div, [.. buttons]).Class("cluster")]) { Id = id }));
    }
}
