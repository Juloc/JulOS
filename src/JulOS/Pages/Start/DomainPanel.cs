using Base.Core;
using Base.Service;
using Base.Ui;
using JulOS.Hub;
using JulOS.Setup;

namespace JulOS.Start;

/// <summary>
/// How far Caddy is with the domain, in the three rows the owner understands (decision 135): the name in DNS, the certificate, the address answers. Each row says all names at once: done when every name is, failed when one is, else it runs. Caddy's door says nothing of the
/// ports 80 and 443, so the page asks for them in words before the domain is handed over and shows no row for them (C-03). Written by the page and by the part the region asks again, so the same markup comes from one place.
/// </summary>
public sealed class DomainPanel(SetupStatus? status, string? error) : IComponent
{
    /// <summary>Whether nothing more will change: every row done, or the apply failed for good.</summary>
    public static bool IsFinal(SetupStatus? status, string? error) => status is null ? error is not (null or "setup.unreachable") : status.Error is not null || Rows(status).All(r => r.State == ApplyState.Done);

    /// <summary>Whether the domain works: no failed apply and every row done. Only then is the choice "with a domain" fixed.</summary>
    public static bool Works(SetupStatus status) => status.Error is null && Rows(status).All(r => r.State == ApplyState.Done);

    /// <summary>
    /// The text key of a code of Caddy or of our own door (<c>setup_done</c>, <c>setup.unreachable</c>, <c>invalid_domain</c>): only a code of the known list (<see cref="SetupCodes.Known"/>) makes a key; anything else is the generic <c>err.setup.unknown</c>.
    /// A key is never built from what another server wrote.
    /// </summary>
    public static string TextKey(string? code)
    {
        var plain = code is null ? "" : code.StartsWith("setup.", StringComparison.Ordinal) ? code["setup.".Length..] : code.StartsWith("setup_", StringComparison.Ordinal) ? code["setup_".Length..] : code;
        return SetupCodes.Known.Any(k => (k.StartsWith("setup_", StringComparison.Ordinal) ? k["setup_".Length..] : k) == plain) ? "err.setup." + plain : "err.setup.unknown";
    }

    private static ApplyState Of(string state) => state switch { "done" => ApplyState.Done, "failed" => ApplyState.Failed, _ => ApplyState.Running };

    private static ApplyStep[] Rows(SetupStatus s)
    {
        var dns = SetupRules.RowState(s.Steps.Select(x => x.Dns), "seen", "wrong_address");
        var cert = SetupRules.RowState(s.Steps.Select(x => x.Cert), "issued", "failed");
        var live = SetupRules.RowState(s.Steps.Select(x => x.Route), "live");
        return
        [
            new("start.addr.st.dns", Of(dns), "start.addr.st.dns." + dns),
            new("start.addr.st.cert", cert == "run" && dns != "done" ? ApplyState.Waiting : Of(cert), "start.addr.st.cert." + cert),
            new("start.addr.st.live", live == "run" && cert != "done" ? ApplyState.Waiting : Of(live), "start.addr.st.live." + live),
        ];
    }

    public void Write(ref Html h)
    {
        List<IComponent> parts = [];
        if (status is not null)
        {
            parts.Add(new ApplySteps("start.addr.status", Rows(status)));
            if (status.Error is { } code) parts.Add(new Notice("danger", new T(TextKey(code))));
        }
        else parts.Add(new Notice("warn", new T(TextKey(error ?? "setup_failed"))));
        new El(Tag.Div, [.. parts]).Class("stack").Write(ref h);
    }
}

/// <summary>The live status of the domain as a part: the region asks it again (the stream names <see cref="SetupTicker.Region"/>); it reads Caddy once and asks for the next tick while something runs. The owner alone.</summary>
[Part(AddressPage.StatusPart, HubPermissions.Centre)]
public sealed class DomainStatusPart(ReadDomainSetup read, SetupTicker ticker) : Part
{
    private SetupStatus? _status;
    private string? _error;

    public override string? TitleKey => "start.addr.status";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok && result.Error!.Code == "hub.owner_only") { c.Fail(result.Error); return; }          // not the owner: no part, not a panel with the refusal in it
        _status = result.Ok ? result.Value : null;
        _error = result.Ok ? null : result.Error!.Code;
        if (!DomainPanel.IsFinal(_status, _error)) ticker.Arm();
    }

    public override IComponent Define() => new DomainPanel(_status, _error);
}
