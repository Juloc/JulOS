using Base.Core;

namespace JulOS.Hub;

/// <summary>One app with the people who may be given a role in it and the roles they have (<see cref="People"/> are the active people, the owner first), and the people who asked for access and wait (<see cref="Requests"/>, decision 28).</summary>
public sealed record AppDetail(AppView App, IReadOnlyList<AppPerson> People, IReadOnlyList<AppAssignment> Assignments, IReadOnlyList<JulOS.Access.AppRequest> Requests, JulOS.Links.LinkView? Link = null)
{
    /// <summary>The app as a person is shown it: <see cref="App"/> with the name every page uses (the stored name stays in <see cref="App"/> for the form that changes it).</summary>
    public AppView Shown { get; init; } = App;

    /// <summary>The app is one of the family and has an address for logout tokens: it is told when a person's access ends and ends keys and links itself.</summary>
    public bool HearsAccessEnd { get; init; }
}
