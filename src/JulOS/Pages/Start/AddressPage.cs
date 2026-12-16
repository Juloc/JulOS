using Base.Core;
using Base.Service;
using Base.Ui;
using Base.Web;
using JulOS.Hub;
using JulOS.Setup;

namespace JulOS.Start;

/// <summary>
/// The step "address" of the guided setup (decision 135): "only at home" (the note about julos.local, the certificate to load when the start package left one, and the guide to trust it on a device, as tabs) or "with a domain of my own" (the domain, the DNS provider Caddy takes with
/// its token and the live status of what Caddy does). The choice is a radio group and the part that belongs to it shows by the style (no script, PAGE-01). The domain is handed to Caddy once (<see cref="StartDomainSetup"/>, Caddy's setup door, decision 128); after that the page
/// shows how far it is, as a live region that asks Caddy again every few seconds while something runs (and a reload without script). The page is the one the frame opens (<c>?setup=address</c>); its own button leads on with <see cref="SetupFrame.AfterStep"/>. The owner alone.
/// </summary>
// Budget: three calls (the choice, Caddy's status, the post's second call); the status asks Caddy once, bounded (CaddySetup.Limit)
[Budget(Calls = 3)]
[Page(Address, HubPermissions.Centre, MaxBody = 4096)]
public sealed class AddressPage(ReadSetupAddress read, ReadDomainSetup status, SaveSetupAddress save, StartDomainSetup start, SetupTicker ticker) : Page
{
    public const string Address = "/start/address", StatusPart = "/start/address/status", CertificateAddress = "/start/address/certificate";
    private const string Key = SetupSteps.Address;

    private static readonly string[] Systems = ["iphone", "android", "windows", "mac"];

    private SetupAddressView _view = new(null, false);
    private SetupStatus? _status;
    private string? _statusError;
    private string _start = SetupRules.Home;
    private string? _foreign;
    private string _os = "iphone";

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
        if (c.Query("os") is { } os && Systems.Contains(os)) _os = os;
        if (c.Query("how") is SetupRules.Domain) _start = SetupRules.Domain;          // a link to the second tile (also what a browser without script follows)
        if (_view.Chosen != SetupRules.Domain) return;
        var asked = await c.Run(status, default);
        _status = asked.Ok ? asked.Value : null;
        _statusError = asked.Ok ? null : asked.Error!.Code;
        // Caddy holds a setup for a domain that is not the one handed over here: it is told so and not shown as the owner's
        _foreign = _status is not null && _view.Domain is not null && !string.Equals(_status.Domain, _view.Domain, StringComparison.OrdinalIgnoreCase) ? SetupRules.CleanDomain(_status.Domain) ?? "?" : null;
        if (_foreign is null && !DomainPanel.IsFinal(_status, _statusError)) ticker.Arm();
    }

    private static Error Wrong(string field, string code) => new(ErrorKind.Invalid, "invalid", "Some fields are not valid.", new Dictionary<string, string> { [field] = code });

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var how = form.Get("how");
        var act = form.Get("do");
        var chosen = await c.Run(read, default);
        if (!chosen.Ok) return PageResult.Fail(chosen.Error!);
        if (how == SetupRules.Home)
        {
            // back to "home" is possible until the domain works: only Caddy knows, so the page asks it (a Caddy that does not answer or knows no setup does not hold the owner)
            if (chosen.Value.Chosen == SetupRules.Domain && await c.Run(status, default) is { Ok: true } now && DomainPanel.Works(now.Value)) return PageResult.Again(Wrong("how", "start.addr.fixed"));
            var saved = await c.Run(save, new SetupAddressInput(SetupRules.Home));
            return saved.Ok ? PageResult.Redirect(SetupFrame.AfterStep(Key)) : PageResult.Again(saved.Error!);
        }
        if (how != SetupRules.Domain) return PageResult.Again(Wrong("how", "start.addr.how"));
        // handed over already: the press only goes on (or, from another page of the choice, shows the status); "try again" goes on to the door below
        if (chosen.Value.Chosen == SetupRules.Domain && act != "retry") return PageResult.Redirect(act == "go" ? SetupFrame.AfterStep(Key) : StartParts.Own(Key));

        var domain = SetupRules.CleanDomain(form.Get("domain"));
        if (domain is null) return PageResult.Again(Wrong("domain", "start.addr.domain"));
        var provider = SetupRules.ProviderOf(form.Get("provider"));
        Dictionary<string, string>? token = null;
        if (provider is not null)
        {
            token = [];
            var empty = new Dictionary<string, string>();
            foreach (var member in provider.Token)
            {
                var value = form.Get("token_" + member).Trim();
                if (value.Length is 0 or > 200) empty["token_" + member] = "start.addr.token";
                else token[member] = value;
            }
            if (empty.Count > 0) return PageResult.Again(new Error(ErrorKind.Invalid, "invalid", "Some fields are not valid.", empty));
        }
        var started = await c.Run(start, new DomainSetupInput(domain, provider is null ? SetupModes.Names : SetupModes.Wildcard, provider?.Kind, token, [.. SetupRules.Names]));
        if (!started.Ok)
        {
            if (started.Error!.Code != "setup.done") return PageResult.Again(started.Error!);
            // Caddy takes the setup ONCE and holds one: either the owner's own (a first press whose answer got lost: the choice is kept, the status tells the rest) or another one, which is never shown as his
            var held = await c.Run(status, default);
            if (held.Ok && !string.Equals(held.Value.Domain, domain, StringComparison.OrdinalIgnoreCase)) return PageResult.Again(Wrong("domain", "start.addr.other"));
            if (act == "retry") return PageResult.Again(started.Error!);          // Caddy has it and does not take it again: the owner changes it on Caddy's own pages (the text says so)
        }
        var kept = await c.Run(save, new SetupAddressInput(SetupRules.Domain, domain));
        return kept.Ok ? PageResult.Redirect(StartParts.Own(Key)) : PageResult.Again(kept.Error!);
    }

    public override void Define(PageBody page)
    {
        StartParts.Head(page, "start.addr.title", "start.addr.sub");
        var handed = _view.Chosen == SetupRules.Domain;
        const string id = "start-address";
        var primary = handed
            ? new Button("start.next", ButtonKind.Primary) { IconName = Ic.Right, Name = "do", Value = "go" }
            : new Button("start.next", ButtonKind.Primary) { IconName = Ic.Right };
        var form = new Form(Address + "?" + SetupFrame.Param + "=" + Key,
            new ProblemNotice(Form.Problem),
            StartParts.Key(Key),
            new ChoiceTiles("how", "start.addr.how", Form, [new(SetupRules.Home, "start.addr.home", "start.addr.home_line"), new(SetupRules.Domain, "start.addr.domain_choice", "start.addr.domain_line")], _view.Chosen ?? _start),
            new El(Tag.Div, HomePart()).Class("stack").Class("start-when-home"),
            new El(Tag.Div, DomainPart(handed)).Class("stack").Class("start-when-domain"),
            StartParts.End(Key, primary, false)) { Id = id, Confirms = StartDomainSetup.Purpose };
        page.Add(new El(Tag.Div, new Card(null, form)).Class("start-addr"));
    }

    // ---- at home ----

    private IComponent[] HomePart()
    {
        var os = _os;
        string Href(string to) => Address + "?" + SetupFrame.Param + "=" + Key + "&os=" + to;
        List<IComponent> part =
        [
            new Notice("info", new T("start.addr.home_note")),
            new El(Tag.H3, new T("start.addr.trust")).Class("ct"),
            new Capsule("start.addr.device", [.. Systems.Select(s => new NavLink(Href(s), "start.addr.os." + s, s == os))]),
            new ApplySteps("start.addr.guide", [.. new[] { 1, 2, 3 }.Select(n => new ApplyStep($"start.addr.os.{os}.{n}", ApplyState.Waiting, $"start.addr.os.{os}.{n}.note"))]),
        ];
        part.Add(_view.Certificate
            ? new El(Tag.Div, new LinkButton(CertificateAddress, "start.addr.cert", ButtonKind.Tonal) { IconName = "download" }).Class("cluster")
            : new Notice("warn", new T("start.addr.cert_missing")));
        part.Add(new El(Tag.P, new T("start.addr.later")).Class("field-hint"));
        return [.. part];
    }

    // ---- with a domain ----

    /// <summary>The fields of the domain step: the domain (kept), the note on DNS and ports, the provider and its token (never kept: a password field is never written back).</summary>
    private IComponent[] DomainFields(string start)
    {
        var provider = SetupRules.Providers[0];
        Choice[] providers = [new("", "start.addr.provider_none"), .. SetupRules.Providers.Select(p => new Choice(p.Kind, "start.addr.provider." + p.Kind))];
        List<IComponent> token = [];
        foreach (var member in provider.Token)
            token.Add(new FormControl("token_" + member, "start.addr.token." + provider.Kind + "." + member, Form, member == "customer_number" ? ControlKind.Text : ControlKind.Password, 200).Hints("off").Raw());
        token.Add(new FoldCard("start.addr.where", new ApplySteps("start.addr.where_steps", [.. new[] { 1, 2, 3 }.Select(n => new ApplyStep($"start.addr.token.{provider.Kind}.step{n}", ApplyState.Waiting, $"start.addr.token.{provider.Kind}.step{n}.note"))])));
        return
        [
            new FormControl("domain", "start.addr.domain_field", Form, ControlKind.Text, 253, start).Hint("start.addr.domain_hint").Hints("off", "url").Raw(),
            new Notice("info", new T("start.addr.dns_note")),
            new FormSelect("provider", "start.addr.provider", Form, providers, "").Hint("start.addr.provider_hint"),
            new El(Tag.Div, [.. token]).Class("stack").Class("start-when-netcup"),
            new El(Tag.P, new T("stepup.for." + StartDomainSetup.Purpose)).Class("field-hint"),
        ];
    }

    private IComponent[] DomainPart(bool handed) => handed ? HandedPart() : DomainFields("");

    private IComponent[] HandedPart()
    {
        // another setup in Caddy: told, not shown as the owner's
        if (_foreign is { } other)
            return [new Notice("warn", new Say("start.addr.foreign", ("domain", other))), new El(Tag.P, new T("start.addr.foreign_text")).Class("field-hint")];
        var done = DomainPanel.IsFinal(_status, _statusError);
        var works = _status is not null && DomainPanel.Works(_status);
        List<IComponent> part =
        [
            new El(Tag.H3, new T("start.addr.status")).Class("ct"),
            new LiveRegion(SetupTicker.Region, StatusPart, SetupTicker.Stream, new DomainPanel(_status, _statusError)),
            new El(Tag.P, new T("start.addr.go_on")).Class("field-hint"),
        ];
        if (!done) part.Add(new NoScriptRefresh(5));
        // not working (failed or still running): the form again with the values kept ("try again"), and the other tile ("only at home") stays open until the domain works
        if (!works)
        {
            part.Add(new El(Tag.H3, new T("start.addr.retry_title")).Class("ct"));
            part.Add(new El(Tag.P, new T("start.addr.retry_text")).Class("muted"));
            part.AddRange(DomainFields(_view.Domain ?? _status?.Domain ?? ""));
            part.Add(new El(Tag.Div, new Button("start.addr.retry", ButtonKind.Tonal) { Name = "do", Value = "retry" }).Class("cluster"));
        }
        return [.. part];
    }
}
