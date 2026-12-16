using Base.Ui;
using Base.Web;
using JulOS.Setup;

namespace JulOS.Start;

/// <summary>
/// What the pages of the guided setup have in common (decision 135): the keys, the way back and the one row at the foot of every step. The pages are the pages the base's frame opens (<c>?setup=&lt;key&gt;</c>); they never carry a wizard of their own: the frame
/// leads, the banner over the page is the base's, and a step's own form is its "Weiter" (<c>HasForm</c>).
/// </summary>
internal static class StartParts
{
    /// <summary>The steps in the order the frame shows them, to find the one before.</summary>
    private static readonly string[] Order = [SetupSteps.Address, SetupSteps.Apps, SetupSteps.Backup, SetupSteps.Family];

    /// <summary>The key of the step this page was opened from, else its own (a page opened any other way still knows its place).</summary>
    public static string KeyOf(PageContext c, string own) => SetupFrame.From(c) ?? own;

    /// <summary>The address of a step's page with the frame's own mark, so it carries the banner.</summary>
    public static string Own(string key) => SetupSteps.PathOf(key) + "?" + SetupFrame.Param + "=" + key;

    /// <summary>Where "Zurück" goes: the page of the step before, or the frame's card of this step when it is the first of the guide.</summary>
    public static string Back(string key)
    {
        var i = Array.IndexOf(Order, key);
        return i > 0 ? Own(Order[i - 1]) : SetupFrame.Address + "?step=" + key;
    }

    /// <summary>
    /// The one row at the foot of a step: Zurück (quiet and small), "Später" where the step may be put off (a second button of the same form that posts the frame's own skip, so a half-filled form costs nothing), and the primary at the right. It stays on ONE line (the style of
    /// <c>start-end</c>): the three are short words.
    /// </summary>
    public static IComponent End(string key, IComponent? primary, bool maySkip) =>
        new El(Tag.Div,
            [new LinkButton(Back(key), "start.back", ButtonKind.Quiet) { IconName = Ic.Left, Mini = true },
             .. maySkip ? new IComponent[] { new Button("start.later", ButtonKind.Quiet) { FormAction = SetupFrame.Address, Name = "do", Value = "skip", NoValidate = true } } : Array.Empty<IComponent>(),
             .. primary is null ? Array.Empty<IComponent>() : [primary]]).Class("cluster").Class("start-end");

    /// <summary>The field that tells the frame which step a skip is for.</summary>
    public static IComponent Key(string key) => new HiddenField("key", key);

    /// <summary>The page's head: the title of the step and, under it, one quiet line of what it is for.</summary>
    public static void Head(PageBody page, string titleKey, string? subKey) 
    {
        page.Title(titleKey).Layout("narrow stack");
        if (subKey is not null) page.Sub(subKey);
    }
}
