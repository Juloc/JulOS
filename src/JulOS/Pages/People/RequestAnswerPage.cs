using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Ui;
using JulOS.Access;
using JulOS.Hub;

namespace JulOS.People;

/// <summary>
/// The buttons of the owner's notification of a request (Allow, Refuse): a post alone, the owner alone (the services check it). The same outcome as on <c>/persons</c>; the pipeline brings the person back to where they pressed, with the hint. A request that is not there anymore is
/// "already answered", never an error.
/// </summary>
[Budget(Calls = 3, Trips = 20)]
[Page("/persons/answer/{app:guid}/{user:guid}/{what}", HubPermissions.Centre, PostOnly = true, MaxBody = 4096)]
public sealed class RequestAnswerPage(ReadPeopleAccess access, RequestAnswering answering) : Page
{
    public override ValueTask Load(PageContext c) => ValueTask.CompletedTask;

    public override async ValueTask<PageResult> Post(PageContext c, FormData form)
    {
        var what = c.Route("what");
        if (what is not ("allow" or "refuse")) return PageResult.Fail(Error.NotFound());
        var appId = c.RouteGuid("app") ?? Guid.Empty;
        var userId = c.RouteGuid("user") ?? Guid.Empty;
        var a = await c.Run(access, default);
        if (!a.Ok) return PageResult.Fail(a.Error!);
        if (a.Value.Requests.FirstOrDefault(r => r.AppId == appId && r.UserId == userId) is not { } request) return PageResult.Redirect("/persons", "persons.already_answered");
        var allow = what == "allow";
        if (await answering.AnswerAsync(c, request, a.Value.Apps.FirstOrDefault(x => x.Id == appId)?.DefaultRole, allow) is { } error)
            return error.Code == "access.request_missing" ? PageResult.Redirect("/persons", "persons.already_answered") : PageResult.Fail(error);
        return PageResult.Redirect("/persons", allow ? "persons.answered_allow" : "persons.answered_refuse", item: new HintItem(AnswerNames.Kind(appId, allow), userId));
    }

    public override void Define(PageBody page) => page.Title("persons.title");
}

/// <summary>
/// The names of the hint after an answer ("Ben may use School Notes now"): the hint carries no words (decision 571), only the person's id and a kind that holds the start of the app's id; this looks both names up for the caller, the owner alone.
/// </summary>
public sealed class AnswerNames(IServiceProvider services, TextCatalog texts) : IHintNames
{
    private const int AppDigits = 14;

    public static string Kind(Guid app, bool allow) => (allow ? "y" : "n") + app.ToString("N")[..AppDigits];

    public async ValueTask<string?> NameOf(string kind, Guid id, Caller caller, CancellationToken ct)
    {
        if (kind.Length != AppDigits + 1 || kind[0] is not ('y' or 'n')) return null;
        var scope = services.GetRequiredService<RequestScope>();
        var overview = await scope.Run(services.GetRequiredService<ReadPeopleAccess>(), default, ct);
        var person = await scope.Run(services.GetRequiredService<ReadPerson>(), id, ct);
        if (!overview.Ok || !person.Ok) return null;
        // the whole sentence, in the caller's language: a hint has one place for words of the data
        return overview.Value.Apps.FirstOrDefault(a => a.Id.ToString("N").StartsWith(kind[1..], StringComparison.Ordinal)) is { } app
            ? PersonParts.Words(texts, caller.Language, kind[0] == 'y' ? "persons.allowed_done" : "persons.refused_done").Replace("{name}", person.Value.Person.Name).Replace("{app}", app.Name)
            : null;
    }
}
