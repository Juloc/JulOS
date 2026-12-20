using Base.Core;
using Base.Service;
using Base.Ui;
using JulOS.Hub;
using JulOS.Setup;

namespace JulOS.Diagnose;

/// <summary>
/// A moment as the page words it: the day in words and the time of day on a 24 hour clock (<c>Heute, 08:12</c>); the days further away show the short date of the family (<c>14.12., 20:12</c>, the year only when it is not this year), never the ISO date.
/// <paramref name="inSentence"/> writes the day word in small letters (<c>seit heute, 08:12</c>), as a German sentence wants it.
/// </summary>
internal sealed class When(DateTimeOffset at, bool inSentence = false) : IComponent
{
    private static string Two(int n) => n.ToString("00", System.Globalization.CultureInfo.InvariantCulture);

    public void Write(ref Html h)
    {
        var key = Format.DayDiff(at, h.Context.Now, h.Context.Zone) switch { 0 => "fmt.today", -1 => "fmt.yesterday", 1 => "fmt.tomorrow", _ => null };
        if (key is null)
        {
            var day = TimeZoneInfo.ConvertTime(at, h.Context.Zone);
            var year = TimeZoneInfo.ConvertTime(h.Context.Now, h.Context.Zone).Year;
            var date = day.Year == year
                ? new Say("diagnose.day", ("d", Two(day.Day)), ("m", Two(day.Month)))
                : new Say("diagnose.day_year", ("d", Two(day.Day)), ("m", Two(day.Month)), ("y", day.Year.ToString(System.Globalization.CultureInfo.InvariantCulture)));
            date.Write(ref h);
        }
        else if (inSentence) h.Text(System.Text.Encoding.UTF8.GetString(h.Texts.Get(key)).ToLowerInvariant());
        else h.T(key);
        h.Text(", ");
        h.Clock(at);
    }
}

/// <summary>The rows of one line of the page: a round icon, the name, a second line, a badge and, when there is one, a button; written once so every section looks the same.</summary>
internal static class DiagRow
{
    public static ListRow Of(string icon, IComponent title, IComponent? sub, string badgeKey, string badgeKind, IComponent? button = null, bool danger = false, string? href = null) =>
        new(new Lead(icon), title, sub, button is null ? [new Badge(badgeKey, badgeKind)] : [new Badge(badgeKey, badgeKind), button]) { Danger = danger, Href = href };

    /// <summary>The badge a state of Caddy's setup shows: its text key and kind (the words are fixed, anything unknown is "unknown").</summary>
    public static (string Key, string Kind) Dns(string state) => state switch
    {
        "seen" => ("diagnose.dns.seen", "ok"), "wrong_address" => ("diagnose.dns.wrong", "warn"), "waiting" => ("diagnose.dns.waiting", "wait"), _ => ("diagnose.state.unknown", ""),
    };

    public static (string Key, string Kind) Cert(string state) => state switch
    {
        "issued" => ("diagnose.cert.issued", "ok"), "failed" => ("diagnose.cert.failed", "danger"), "waiting" => ("diagnose.cert.waiting", "wait"), _ => ("diagnose.state.unknown", ""),
    };

    public static (string Key, string Kind) Route(string state) => state switch
    {
        "live" => ("diagnose.route.live", "ok"), "waiting" => ("diagnose.route.waiting", "wait"), _ => ("diagnose.state.unknown", ""),
    };
}

/// <summary>
/// "Domain and DNS" and "Certificates" of the diagnose page, from Caddy's setup door (<see cref="ReadDomainSetup"/>: one outside call of at most 15 seconds, so it is a part of fixed height, SHELL-02). What the
/// door gives is the state of each name (its DNS entry, its certificate, its route); no expiry date, no address and no DNS provider come with it, so none is shown and there is no "renew" button.
/// A door that is not set up, cannot be reached or says no is told in one quiet line in each card, so the room stays the same.
/// </summary>
[Part(DiagnoseDomainPart.Address, HubPermissions.Centre)]
public sealed class DiagnoseDomainPart(ReadDomainSetup read) : Part
{
    public const string Address = "/settings/diagnose/part/domain", Pad = "diag-domain";

    /// <summary>The most names the part shows (the skeleton is sized for them); Caddy takes ten.</summary>
    public const int Shown = 3;

    private SetupStatus? _status;
    private Error? _error;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (result.Ok) { _status = result.Value; return; }
        if (!result.Error!.Code.StartsWith("setup.", StringComparison.Ordinal)) { c.Fail(result.Error); return; }          // not the owner, a bad session: the refusal; only Caddy's own codes are told in a line
        _error = result.Error;
    }

    private static string NameOf(SetupStatus s, SetupStep step) => step.Name.Contains('.') ? step.Name : step.Name + "." + s.Domain;

    public override IComponent Define()
    {
        var note = _error is null ? null : new Muted(new T("err." + _error.Code));
        if (_status is null) return new El(Tag.Div, Section("diagnose.domain", note), Section("diagnose.certs", note)).Class("stack");
        var s = _status;
        var shown = s.Steps.Take(Shown).ToList();
        var more = s.Steps.Count - shown.Count;
        IComponent? tail = more > 0 ? new Muted(new Say("diagnose.more", ("n", more.ToString(System.Globalization.CultureInfo.InvariantCulture)))) : null;
        var fail = s.Error is null ? null : new Notice("danger", new T("err.setup." + (Known(s.Error) ? s.Error : "failed")));
        var domainRows = shown.Select(step =>
        {
            var (k, kind) = DiagRow.Dns(step.Dns);
            var (rk, _) = DiagRow.Route(step.Route);
            return (IComponent)DiagRow.Of(Ic.Globe, new Text(NameOf(s, step)), new T(rk), k, kind);
        });
        var certRows = shown.Select(step =>
        {
            var (k, kind) = DiagRow.Cert(step.Cert);
            return (IComponent)DiagRow.Of(Ic.Lock, new Text(NameOf(s, step)), null, k, kind);
        });
        return new El(Tag.Div,
            Section("diagnose.domain", fail, new RowList(domainRows), tail),
            Section("diagnose.certs", null, new RowList(certRows), tail)).Class("stack");
    }

    private static bool Known(string code) => code is "failed" or "done" or "forbidden" or "unreachable" or "off" or "not_started" or "invalid_request" or "invalid_domain" or "invalid_names" or "name_refused";

    private static IComponent Section(string titleKey, IComponent? first, params IComponent?[] rest) =>
        new Card(titleKey, [.. new[] { first }.Concat(rest).OfType<IComponent>()]);
}

/// <summary>
/// "Versions" of the diagnose page: JulOS itself and the linked apps that the store knows, each with the version it tells and the one of the store's catalog (<see cref="ReadDiagnoseVersions"/>: the docker app's
/// catalog and one read of every app's about, so it is a part of fixed height). A line whose app did not answer says so instead of a version. The docker app and Caddy are not listed: nothing tells JulOS their version.
/// </summary>
[Part(DiagnoseVersionsPart.Address, HubPermissions.Centre)]
public sealed class DiagnoseVersionsPart(ReadDiagnoseVersions read) : Part
{
    public const string Address = "/settings/diagnose/part/versions";

    /// <summary>The most apps the part shows; the skeleton is sized for them.</summary>
    public const int Shown = 4;

    private DiagVersions _view = null!;

    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, default);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _view = result.Value;
    }

    public override IComponent Define()
    {
        var rows = new List<IComponent>
        {
            new ListRow(new Lead(Ic.Monitor), new T("diagnose.ver.julos"), new Say("diagnose.ver.running", ("version", _view.JulOS), ("base", _view.JulOSBase))),
        };
        foreach (var a in _view.Apps.Take(Shown))
        {
            IComponent sub = a.Reached
                ? a.Running is null ? new T("diagnose.ver.unknown") : new Say(a.Base is null ? "diagnose.ver.only" : "diagnose.ver.running", ("version", a.Running), ("base", a.Base ?? ""))
                : new T("diagnose.ver.unreached");
            var outdated = a.Reached ? DiagnoseRules.Outdated(a.Running, a.Catalog) : null;
            if (outdated == true) sub = new El(Tag.Span, sub, new Text(" · "), new Say("diagnose.ver.available", ("version", a.Catalog!)));
            rows.Add(outdated switch
            {
                true => DiagRow.Of(Ic.Grid, new Text(a.Name), sub, "diagnose.ver.update", "wait"),
                false => DiagRow.Of(Ic.Grid, new Text(a.Name), sub, "diagnose.ver.current", "ok"),
                null => new ListRow(new Lead(Ic.Grid), new Text(a.Name), sub),
            });
        }
        var more = _view.Apps.Count - Shown;
        IComponent[] tail = more > 0 ? [new Muted(new Say("diagnose.more", ("n", more.ToString(System.Globalization.CultureInfo.InvariantCulture))))] : [];
        return new Card("diagnose.versions", [new RowList(rows), .. tail, .. (_view.CatalogReached ? [] : new IComponent[] { new Muted("diagnose.ver.no_catalog") })]);
    }
}
