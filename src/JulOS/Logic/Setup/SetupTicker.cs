using Base.Web;

namespace JulOS.Setup;

/// <summary>
/// What makes the status of the domain refresh itself (decision 135): the live region of the step "address" is asked again when the stream names it, and nothing in JulOS knows when Caddy has moved. So the page and the part, while something still runs, ask for a
/// tick: after a few seconds the region is named once, the part reads Caddy again and asks for the next tick when it is still not final. No worker and nothing stored: a page nobody looks at asks for nothing, and one tick stands for all the pages that wait (a second ask while one is armed is
/// the same tick). Without script the page reloads itself (<see cref="Base.Ui.NoScriptRefresh"/>).
/// </summary>
public sealed class SetupTicker(LiveHub hub)
{
    public const string Stream = "/api/live/setup", Topic = "setup.status", Region = "setup-domain";

    public static readonly TimeSpan Every = TimeSpan.FromSeconds(4);

    private int _armed;

    /// <summary>Names the region once after <see cref="Every"/>, unless a tick is armed already.</summary>
    public void Arm()
    {
        if (Interlocked.CompareExchange(ref _armed, 1, 0) != 0) return;
        _ = Task.Run(async () =>
        {
            try { await Task.Delay(Every); }
            finally { Volatile.Write(ref _armed, 0); }
            hub.PublishRegion(Topic, Region);
        });
    }
}
