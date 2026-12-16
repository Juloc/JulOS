using Base.Service;
using Base.Ui;

namespace JulOS.Tools;

/// <summary>
/// "Freigaben für Chats" (decision 22): where the person sees every "Für diesen Chat" they gave and ends one or all of them. A grant covers the normal (not dangerous) tools of one app for one chat of one assistant, until the chat ends and 24 hours at most; ending it
/// makes the next call of that chat ask again. Ending only narrows: no "Really?" (SEC-04: a post with the form token). One service call for the list (PERF-01). The chat itself is shown by its first characters only.
/// </summary>
[Page("/approvals/chats", Permissions.Session, MaxBody = 4096)]
public sealed class ChatGrantsPage(ReadChatGrants read, EndChatGrant end, EndAllChatGrants endAll, TimeProvider clock) : Page
{
    private IReadOnlyList<ChatGrant> _grants = [];
    private DateTimeOffset _now;

    public override async ValueTask Load(PageContext c)
    {
        _now = clock.GetUtcNow();
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _grants = result.Value.Grants;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (form.Get("do") == "all")
        {
            var all = await c.Run(endAll, default);
            return all.Ok ? PageResult.Redirect("/approvals/chats", "approvals.chat_ended_all") : PageResult.Again(all.Error!);
        }
        if (!Guid.TryParse(form.Get("id"), out var id)) return PageResult.Again(ToolErrors.Field("id", "tool.grant_missing"));
        var one = await c.Run(end, new GrantEnd(id));
        return one.Ok ? PageResult.Redirect("/approvals/chats", "approvals.chat_ended") : PageResult.Again(one.Error!);
    }

    public override void Define(PageBody page)
    {
        var now = _now;
        var running = _grants.Where(g => g.Active(now)).ToList();
        var over = _grants.Where(g => !g.Active(now)).ToList();
        var runningColumns = new Column<ChatGrant>[]
        {
            new("approvals.chat.col.client", static (ref Html h, ChatGrant g) => h.Text(g.Client)) { Wrap = true },
            new("approvals.chat.col.app", static (ref Html h, ChatGrant g) => h.Text(g.Tool is null ? g.App : g.App + " · " + g.Tool)),
            new("approvals.chat.col.chat", static (ref Html h, ChatGrant g) => h.Text(g.Chat)) { From = ColumnFrom.M, PhoneHide = true },
            new("approvals.chat.col.ends", static (ref Html h, ChatGrant g) => h.Text(h.When(g.ExpiresAt))) { From = ColumnFrom.M },
            new("approvals.chat.col.uses", static (ref Html h, ChatGrant g) => h.Text(g.Uses.ToString(System.Globalization.CultureInfo.InvariantCulture))) { From = ColumnFrom.L, End = true },
            new("approvals.chat.col.end", static (ref Html h, ChatGrant g) => PostButton.Write(ref h, "/approvals/chats", "approvals.chat_end", ButtonKind.Outline, Ic.X, false, ("do", "one"), ("id", g.Id.ToString()))) { End = true },
        };
        var overColumns = new Column<ChatGrant>[]
        {
            new("approvals.chat.col.client", static (ref Html h, ChatGrant g) => h.Text(g.Client)) { Wrap = true },
            new("approvals.chat.col.app", static (ref Html h, ChatGrant g) => h.Text(g.Tool is null ? g.App : g.App + " · " + g.Tool)),
            new("approvals.chat.col.over", static (ref Html h, ChatGrant g) => Badge.Write(ref h, "approvals.chat.by." + (g.EndedBy ?? "expired"), "")),
            new("approvals.chat.col.uses", static (ref Html h, ChatGrant g) => h.Text(g.Uses.ToString(System.Globalization.CultureInfo.InvariantCulture))) { From = ColumnFrom.M, End = true },
        };
        page.Title("approvals.chats_title").Sub("approvals.chats_intro").Action(new LinkButton("/approvals", "approvals.back", ButtonKind.Outline) { IconName = Ic.Left });
        if (running.Count > 1) page.Action(new PostButton("/approvals/chats", "approvals.chat_end_all") { Kind = ButtonKind.Danger, Mini = false, IconName = Ic.X, Fields = [("do", "all")] });
        page.Add(new Card("approvals.chats_running_title",
            new Table<ChatGrant>(running, runningColumns, "approvals.chats_empty") { LabelKey = "approvals.chats_running_title", Empty = new EmptyState(Ic.Bot, "approvals.chats_empty", "approvals.chats_empty_text") }) { Flush = true });
        if (over.Count > 0) page.Add(new Card("approvals.chats_over_title", new Table<ChatGrant>(over, overColumns, "approvals.chats_empty") { LabelKey = "approvals.chats_over_title" }) { Flush = true });
    }
}
