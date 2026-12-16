using Base.Core;

namespace JulOS.Hub;

/// <summary>One app with the people who may be given a role in it and the roles they have (<see cref="People"/> are the active people, the owner first), and the people who asked for access and wait (<see cref="Requests"/>, decision 28).</summary>
public sealed record AppDetail(AppView App, IReadOnlyList<AppPerson> People, IReadOnlyList<AppAssignment> Assignments, IReadOnlyList<JulOS.Access.AppRequest> Requests, JulOS.Links.LinkView? Link = null);
