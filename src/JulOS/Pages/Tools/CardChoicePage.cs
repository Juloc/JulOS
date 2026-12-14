using Base.Service;
using Base.Ui;
using Base.Web;
using Base.Web.Pages;

namespace JulOS.Tools;

/// <summary>
/// Settings, AI, JulOS: the person's one switch for suggestion cards (decision 111). On (the default): a press on a card in the AI app is the person's yes. Off: every suggestion waits under the approvals like any request.
/// The page is the app's own tab of the AI area (<c>BaseAppOptions.AiTab</c>); it works as a plain form post, the script only improves it (PAGE-01).
/// </summary>
[Page(Address, Permissions.Session, MaxBody = 4096)]
public sealed class CardChoicePage(ReadCardChoice read, SaveCardChoice save, BaseAppOptions options) : Page
{
    public const string Address = "/settings/ai-julos";

    private CardChoice _choice = new(true);

    public override async ValueTask Load(PageContext c)
    {
        var r = await c.Run(read, default);
        if (!r.Ok) { c.Fail(r.Error!); return; }
        _choice = r.Value;
    }

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var result = await c.Run(save, new CardChoice(form.Get("cards") == "1"));
        return result.Ok ? PageResult.Redirect(Address, "aicards.saved") : PageResult.Again(result.Error!);
    }

    public override void Define(PageBody page)
    {
        page.Title("aicards.title").Sub("aicards.sub").Layout("narrow stack");
        page.Add(AiTabs.Bar(options, Address));
        page.Add(new Card("aicards.card", new Form(Address,
            new FormSwitch("cards", "aicards.switch", Form, _choice.Enabled, "aicards.switch_hint")) { Id = "aicards-form" }));
        page.Add(new El(Tag.P, new LinkButton("/settings/ai", "aicards.base", ButtonKind.Quiet)));
        // one save per area, in the pill (UI-26)
        page.Add(new ActionBar(null, null, new Button("common.save", ButtonKind.Primary) { FormId = "aicards-form", IconName = Ic.Check }) { Pill = true });
    }
}
