using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Pages;
using JulOS.Ai;

namespace JulOS.Tools;

/// <summary>
/// Settings, AI, JulOS. On top the AI of every linked app of the person (base decision 1064, <see cref="AiAppList"/>): the rows are written at once and complete, their switches pale until the apps were asked (a form the script presses once the page is there; without
/// script its button). Below, the person's one switch for suggestion cards (decision 111). On (the default): a press on a card in the AI app is the person's yes. Off: every suggestion waits under the approvals like any request.
/// The page is the app's own tab of the AI area (<c>BaseAppOptions.AiTab</c>); every switch of the page saves at once, without script each form has the base's own save key (PAGE-01).
/// </summary>
[Page(Address, Permissions.Session, MaxBody = 32768)]
// two parts of one area: the card's setting and the linked apps of the person. A press loads both again, sends the orders and writes a line of history per app it changes, so its trips grow with the apps (an app is asked only by a post).
// Kb: every row is written complete at the first byte (decision 878), its switches once per column and once for a narrow window, about 2 kB an app; measured with 100 linked apps 231 kB.
[Budget(Trips = 30, Kb = 260, Ms = 6000)]
public sealed class CardChoicePage(ReadCardChoice read, SaveCardChoice save, ReadAiApps apps, SendAiOrders orders, BaseAppOptions options) : Page
{
    public const string Address = "/settings/ai-julos";

    private CardChoice _choice = new(true);
    private List<AiRow> _rows = [];
    private bool _hasAi = true;
    private string? _undo;
    private bool _asked;

    /// <summary>The part that asks the apps once: the answer of that post has it empty.</summary>
    private const string StartPart = "ai-start";

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, default);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _choice = r.Value;
        var mine = await c.Run(apps, default);
        if (!mine.Ok) { c.Fail(mine.Error!); return; }
        _rows = [.. mine.Value.Items.Select(a => new AiRow(a, AiAnswer.Waiting))];
        _hasAi = mine.Value.HasAi;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        if (form.Get("do") is { Length: > 0 } what) return await Switches(c, what, form);
        var result = await c.Run(save, new CardChoice(form.Get("cards") == "1"));
        return result.Ok ? PageResult.Redirect(Address, "aicards.saved") : PageResult.Again(result.Error!);
    }

    /// <summary>A press on the list: the orders it means, sent through the service, and the page written from what the apps answered.</summary>
    private async ValueTask<PageResult> Switches(PageContext c, string what, FormData form)
    {
        _asked = true;          // the answer of a press never presses again by itself
        // a post is a page of its own: nothing was loaded for it
        await Load(c);
        var seen = AiAppList.Read(form.Get("have"));
        _rows = [.. _rows.Select(r => r with { Seen = seen.GetValueOrDefault(r.App.Id, AiAnswer.Waiting) })];
        var one = Guid.TryParse(form.Get("app"), out var id) ? _rows.FirstOrDefault(r => r.App.Id == id) : null;
        var on = form.Get("an") == "1";
        List<AiPress> send = what switch
        {
            "stand" => [.. _rows.Select(r => new AiPress(r.App.Id))],
            "nochmal" when one is not null => [new AiPress(one.App.Id)],
            "set" when one is not null && form.Get("was") == "use" => [new AiPress(one.App.Id, Enabled: on)],
            "set" when one is not null && form.Get("was") == "tun" => [new AiPress(one.App.Id, Tools: on)],
            "alle" => AiAppList.AllOn(_rows),
            "zurueck" => AiAppList.ReadUndo(form.Get("undo")),
            _ => [],
        };
        var sent = await c.Run(orders, new AiPresses(send));
        if (!sent.Ok) return PageResult.Again(sent.Error!);
        if (what == "alle") _undo = AiAppList.Undo(send, _rows);
        foreach (var reply in sent.Value.Items)
        {
            var i = _rows.FindIndex(r => r.App.Id == reply.App);
            // a set that was not confirmed leaves the switch where it was and says so at the row
            _rows[i] = reply.Failed && _rows[i].Seen.Sight == AiSight.Ok ? _rows[i] with { Failed = true } : _rows[i] with { Seen = reply.Answer, Failed = reply.Failed };
        }
        return PageResult.Render();
    }

    public override void Define(PageBody page)
    {
        page.Title("aicards.title").Layout("narrow stack");
        page.Add(AiTabs.Bar(options, Address));
        if (_rows.Count > 0)
        {
            page.Add(new Uses("p/AiApps.js"));
            page.Add(AiAppList.Head(_rows, _undo));
            page.Add(AiAppList.List(_rows, _hasAi));
        }
        page.Add(new Card("aicards.card", new Muted("aicards.sub"), new Form(Address,
            new FormSwitch("cards", "aicards.switch", Form, _choice.Enabled, "aicards.switch_hint")) { Autosave = true }));
        page.Add(new El(Tag.P, new LinkButton("/settings/ai", "aicards.base", ButtonKind.Quiet)));
        // a part of its own that only the first ask swaps, so its form leaves with the answers and is pressed once; last on the page, so that nothing below it moves (decision 878)
        IComponent[] ask = !_asked && _rows.Any(a => a.Seen.Sight == AiSight.Waiting)
            ? [new AutoStart(new Form(Address, new HiddenField("do", "stand"), new El(Tag.Noscript, new Button("aiapps.fetch", ButtonKind.Tonal) { IconName = "refresh" }))
                { Layout = "", SwapParts = [AiAppList.HeadPart, AiAppList.ListPart, StartPart] })]
            : [];
        if (_rows.Count > 0) page.Add(new SwapPart(StartPart, ask));
    }

    private sealed class Uses(string file) : IComponent
    {
        public void Write(ref Html h) => h.Use(file);
    }
}
