using Base.Accounts;
using Base.Ui;
using JulOS.Desktop;

namespace JulOS.People;

/// <summary>The words and pictures the pages of the people app share.</summary>
internal static class PersonParts
{
    /// <summary>The key of the role of a person in JulOS: the pinned owner, another administrator or a member.</summary>
    public static string RoleKey(PersonRow p, Guid? owner) => p.Id == owner ? "persons.role.owner" : p.Role == Roles.Admin ? "persons.role.admin" : "persons.role.member";

    public static BadgeKind StateKind(string state) => state switch { PersonState.Active => BadgeKind.Ok, PersonState.Blocked => BadgeKind.Danger, _ => BadgeKind.Wait };

    /// <summary>The picture of an app (the family's set, found from its address), else its first letter.</summary>
    public static Avatar Picture(PersonApp app, AvatarSize size = AvatarSize.Row, bool named = false) =>
        new(app.Name) { Image = FamilyPictures.For(null, app.Address), Square = true, Size = size, Label = named ? app.Name : null };

    /// <summary>"Last active {date}", the invitation's end or "never".</summary>
    public static void Seen(ref Html h, PersonListed p)
    {
        if (p.Person.State == PersonState.Invited) { if (p.InviteUntil is { } until) h.T("people.invite_until", ("date", h.StampText(until))); else h.T("people.invite_expired"); }
        else if (p.Person.LastSeen is { } seen) h.Text(h.StampText(seen));
        else h.T("people.never");
    }

    /// <summary>A moment as a component.</summary>
    public sealed class When(DateTimeOffset at) : IComponent
    {
        public void Write(ref Html h) => h.Stamp(at);
    }

    /// <summary>The line under a name: the role and when the person was last active.</summary>
    public sealed class Line(PersonListed p, Guid? owner) : IComponent
    {
        public void Write(ref Html h)
        {
            h.T(RoleKey(p.Person, owner));
            h.Text(" · ");
            Seen(ref h, p);
        }
    }

    public sealed class StateTag(string state) : IComponent
    {
        public void Write(ref Html h) => Badge.Write(ref h, "people.state." + state, StateKind(state));
    }
}
