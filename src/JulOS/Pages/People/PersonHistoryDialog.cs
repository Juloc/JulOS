using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.People;

/// <summary>
/// The history of one person as a dialog over their page (the owner of the centre alone): what happened to the account, never a secret (AUTH-10). The entries are the base's read (<c>ReadPersonWithHistory</c>); without script it is a page with a way back.
/// </summary>
[Page("/persons/{id:guid}/history", HubPermissions.Centre)]
public sealed class PersonHistoryDialog(ReadPersonAccess access, ReadPersonWithHistory history) : Page
{
    private PersonWithHistory _data = default!;

    private static readonly Column<AuditEntry>[] Columns =
    [
        new("history.event", static (ref Html h, AuditEntry e) =>
        {
            var key = "history." + e.Event;
            if (h.Texts.Has(key)) h.T(key); else h.Text(e.Event);
        }),
        new("history.when", static (ref Html h, AuditEntry e) => h.Stamp(e.At)),
        new("history.from", static (ref Html h, AuditEntry e) => { if (e.Ip is not null) h.Text(e.Ip); }) { From = ColumnFrom.M },
    ];

    public override async ValueTask Load(PageContext c)
    {
        var id = c.RouteGuid("id") ?? Guid.Empty;
        // the owner check of the people app comes first: the base's read alone would let any administrator in
        var allowed = await c.Run(access, id);
        if (!allowed.Ok) { c.Fail(allowed.Error!); return; }
        var result = await c.Run(history, id);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        _data = result.Value;
    }

    public override void Define(PageBody page)
    {
        var back = $"/persons/{_data.Person.Person.Id:D}";
        page.Title("people.history").Back(back);
        page.AddDialog(new DialogCard("people.history", back,
            [new Muted(new Text(_data.Person.Person.Name)), new Table<AuditEntry>(_data.History, Columns, "history.empty") { LabelKey = "people.history" }],
            [], [new LinkButton(back, "persons.done", ButtonKind.Primary) { IconName = Ic.Check }], 'l'));
    }
}
