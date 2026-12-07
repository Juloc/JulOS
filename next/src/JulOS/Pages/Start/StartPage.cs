using Base.Service;
using Base.Ui;

namespace JulOS.Start;

/// <summary>The start page while JulOS is being rebuilt on the base: for any signed-in person, one card that says so (docs/ON-BASE.md).</summary>
[Page("/", Permissions.Session)]
public sealed class StartPage : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override void Define(PageBody page)
    {
        page.Title("start.title");
        page.Add(new Card("start.card", new El(Tag.P, new T("start.text"))));
    }
}
