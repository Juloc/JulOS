namespace Base.Ui;

/// <summary>
/// The sign-in through the hub in a window of its own, for an INSTALLED app (decision 749): a part around the hub's form (<c>&lt;b-hubwindow&gt;</c>, HubWindow.js). An installed app that leaves its own
/// address for the hub is shown by Android in a browser frame, and the frame stayed after the way back; so in an installed app the script opens the hub's flow in a window of its own, the way back lands on
/// <see cref="DonePath"/> there, which tells this window and closes, and this window goes on to the next stop. In a browser tab, in a frame of a desk and without script the form posts here as before (PAGE-01).
/// </summary>
public sealed class HubWindow(IComponent form) : IComponent
{
    /// <summary>The page the window's flow ends on: it tells the app's window and closes (<see cref="HubWindowDone"/>).</summary>
    public const string DonePath = "/sign-in/window";

    public void Write(ref Html h)
    {
        h.Use("c/HubWindow.js");
        new El(Tag.BHubWindow, form).Write(ref h);
    }
}

/// <summary>The part of the page the window's flow ends on (<c>&lt;b-hubdone&gt;</c>): with script it tells the app's window that the sign-in is done and closes the window; the page around it says so and links on.</summary>
public sealed class HubWindowDone(string next) : IComponent
{
    private static readonly Attr DataNext = Attr.Data("next");

    public void Write(ref Html h)
    {
        h.Use("c/HubWindow.js");
        h.Open(Tag.BHubDone); h.Set(DataNext, next); h.Close(Tag.BHubDone);
    }
}
