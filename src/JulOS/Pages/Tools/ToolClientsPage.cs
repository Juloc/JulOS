using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Tools;

/// <summary>
/// "Zugänge" (moved from the old dialog): which AI assistants and agents have shown up, and what each may do in each app: nothing, read, or ask for writes (propose, which is where the buttons of the approvals come from). Rights that grow (a level up, trust) ask "Really?";
/// rights that shrink do not. The page reads the list once and decides the direction from the level it shows (the services refuse the wrong direction anyway: <c>tool.not_wider</c>, <c>tool.not_narrower</c>).
/// </summary>
// One block per client (its facts, its rows, its hint or line about the automatic mode, three or four buttons): with the 50 clients of the budget seed that is about 113 kB, which a list of 50 blocks cannot lose without hiding the hint the owner asked for (decision 139). Calls and trips stay at the default.
[Page("/approvals/clients", Permissions.Session, MaxBody = 4096)]
[Budget(Kb = 130)]
public sealed class ToolClientsPage(ReadToolClients read, SetClientLevel widen, LowerClientLevel narrow, TrustClient trust, UntrustClient untrust, BlockToolClient block, DeleteToolClient delete, SetClientAuto autoOn, EndClientAuto autoOff) : Page
{
    private IReadOnlyList<ClientRow> _clients = [];
    private IReadOnlyList<ClientAppChoice> _apps = [];

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _clients = result.Value.Clients;
        _apps = result.Value.Apps;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (!Guid.TryParse(form.Get("client"), out var client)) return PageResult.Again(ToolErrors.Field("client", "tool.client_missing"));
        switch (form.Get("do"))
        {
            case "trust":
                var t = await c.Run(trust, new ClientTrustInput(client));
                return t.Ok ? PageResult.Redirect("/approvals/clients", "approvals.trusted") : PageResult.Again(t.Error!);
            case "untrust":
                var u = await c.Run(untrust, new ClientTrustInput(client));
                return u.Ok ? PageResult.Redirect("/approvals/clients", "approvals.untrusted") : PageResult.Again(u.Error!);
            case "auto":
                var a = await c.Run(autoOn, new ClientTrustInput(client));
                return a.Ok ? PageResult.Redirect("/approvals/clients", "approvals.auto_set") : PageResult.Again(a.Error!);
            case "auto_off":
                var o = await c.Run(autoOff, new ClientTrustInput(client));
                return o.Ok ? PageResult.Redirect("/approvals/clients", "approvals.auto_ended") : PageResult.Again(o.Error!);
            case "block":
                var b = await c.Run(block, new ClientTrustInput(client));
                return b.Ok ? PageResult.Redirect("/approvals/clients", "approvals.client_stopped") : PageResult.Again(b.Error!);
            case "delete":
                var d = await c.Run(delete, new ClientTrustInput(client));
                return d.Ok ? PageResult.Redirect("/approvals/clients", "approvals.client_deleted") : PageResult.Again(d.Error!);
            case "level":
                if (!Guid.TryParse(form.Get("app"), out var app) || Levels.Parse(form.Get("level")) is null) return PageResult.Again(ToolErrors.Field("level", "tool.level"));
                // a post is a page of its own, nothing was loaded: the narrowing service is tried first (no "Really?") and says "not narrower" when the level goes up, and then the widening one asks "Really?"
                var input = new ClientLevelInput(client, app, form.Get("level"));
                var changed = await c.Run(narrow, input);
                if (!changed.Ok && changed.Error!.Code == "tool.not_narrower") changed = await c.Run(widen, input);
                return changed.Ok ? PageResult.Redirect("/approvals/clients", "approvals.level_saved") : PageResult.Again(changed.Error!);
            default:
                return PageResult.Again(ToolErrors.Field("do", "tool.do"));
        }
    }

    public override void Define(PageBody page)
    {
        page.Title("approvals.clients_title").Sub("approvals.clients_intro").Action(new LinkButton("/approvals", "approvals.back", ButtonKind.Outline) { IconName = Ic.Left });
        page.Add(new Notice("info", new T("approvals.clients_note")));
        if (_clients.Count == 0) { page.Add(new Card(null, new EmptyState(Ic.Bot, "approvals.clients_empty", "approvals.clients_empty_text"))); return; }
        foreach (var k in _clients)
        {
            var rows = new List<IComponent>
            {
                new El(Tag.H2, new Text(k.Name)).Class("ct"),
                new Facts(
                    ("approvals.client.kind", new T(k.Kind == ClientKind.Assistant ? "approvals.client.assistant" : "approvals.client.agent")),
                    ("approvals.client.state", new Badge(k.Active ? "approvals.client.active" : "approvals.client.blocked", k.Active ? "ok" : "danger")),
                    ("approvals.client.last", k.LastUsedAt is { } last ? new Moment(last) : new Muted("approvals.client.never"))),
            };
            // what it may do where: the levels as they are; changing one is the form below (a button for each app of each client would grow with both lists)
            foreach (var a in k.Apps) rows.Add(new El(Tag.P, new El(Tag.Strong, new Text(a.AppName + " ")), new Badge("approvals.level." + ToolStore.Word(a.Level), a.Level == ClientLevel.Propose ? "wait" : "")));
            // the one tap of decision 139: off, a button and what it does; on, the line that says how the client works now
            if (k.Active) rows.Add(k.Auto ? new Muted("approvals.auto_line") : new Muted("approvals.auto_hint"));
            // an automatic client has propose in every app it has no row in: one line, not one per app
            if (k.Auto && k.Active) rows.Add(new El(Tag.P, new El(Tag.Strong, new T("approvals.auto_rest")), new Text(" "), new Badge("approvals.level.propose", "wait")));
            // one small form for the three steps (PERF-04: a form of its own for each button made this page 119 kB with 50 clients); the buttons are the small ones of a list and say which step they post.
            // Stopping and deleting only take rights away: no "Really?", as for a lowered level
            var buttons = new List<IComponent>();
            if (k.Active) buttons.Add(Step(k.Trusted ? "untrust" : "trust", k.Trusted ? "approvals.untrust" : "approvals.trust", "outline", k.Trusted ? Ic.Minus : Ic.Shield));
            if (k.Active) buttons.Add(k.Auto ? Step("auto_off", "approvals.auto_off", "outline", Ic.Minus) : Step("auto", "approvals.auto_on", "outline", Ic.Check));
            if (k.Active) buttons.Add(Step("block", "approvals.client_stop", "outline", Ic.Lock));
            buttons.Add(Step("delete", "approvals.client_delete", "dgo", Ic.Trash));
            rows.Add(new Form("/approvals/clients", new HiddenField("client", k.Id.ToString()), new El(Tag.Div, [.. buttons]).Class("cluster")) { Layout = "" });
            page.Add(new Card(null, [.. rows]));
        }
        // one form for all: choose a client, an app and what it may do (a long list of apps would otherwise be repeated for every client)
        const string id = "level-form";
        var clients = _clients.Select(k => new Choice(k.Id.ToString(), "", Text: k.Name)).ToArray();
        var apps = _apps.Select(a => new Choice(a.AppId.ToString(), "", Text: a.Name)).ToArray();
        var levels = new[] { new Choice("propose", "approvals.level.propose"), new Choice("read", "approvals.level.read"), new Choice("none", "approvals.level.none") };
        page.Add(new Card("approvals.level_title", new Muted("approvals.level_text"),
            new Form("/approvals/clients", new HiddenField("do", "level"), new ProblemNotice(Form.Problem),
                new FormSelect("client", "approvals.level_client", Form, clients),
                new FormSelect("app", "approvals.level_app", Form, apps),
                new FormSelect("level", "approvals.level_level", Form, levels),
                new Button("common.save") { IconName = Ic.Check }) { Id = id }));
    }

    /// <summary>A small button of a client's form: it posts its step in the field "do" (the look is the base's own button classes, as <see cref="PostButton"/> writes them).</summary>
    private static El Step(string step, string labelKey, string look, string icon) =>
        new El(Tag.Button, new Icon(icon), new T(labelKey)).Class("btn").Class(look).Class("sm").Set(Attr.Type, "submit").Set(Attr.NameOf, "do").Set(Attr.Value, step);
}
