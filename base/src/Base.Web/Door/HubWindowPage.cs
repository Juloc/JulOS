using Base.Service;
using Base.Ui;

namespace Base.Web.Door;

/// <summary>
/// Where the hub's flow ends when an installed app opened it in a window of its own (decision 749, <see cref="HubWindow"/>): with script the page tells the app's window that the sign-in is done and closes;
/// without script, or when the browser keeps the window open, it says so and links on. It reads nothing and changes nothing: the session was made by the hub's way back before it came here.
/// The next stop is a path of this server only.
/// </summary>
[Page(HubWindow.DonePath, PageAttribute.Public)]
internal sealed class HubWindowPage(DoorBrand brand) : Page
{
    private string _next = "/";

    public override ValueTask Load(PageContext c)
    {
        _next = RequestChecks.LocalOrNull(c.Query("next")) ?? "/";
        return ValueTask.CompletedTask;
    }

    public override void Define(PageBody page) =>
        page.Door().Title("auth.window_title").Add(new AuthCard(brand.Mark, "auth.window_title", new T("auth.window_line"), null, 0, 0,
            new HubWindowDone(_next), new LinkButton(_next, "auth.window_go", ButtonKind.Primary) { Wide = true }));
}
