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
    public static Avatar Picture(PersonApp app, AvatarSize size = AvatarSize.Row, bool named = false) => Picture(app.Name, app.Address, size, named);

    public static Avatar Picture(string name, string? address, AvatarSize size = AvatarSize.Row, bool named = false) =>
        new(name) { Image = FamilyPictures.For(null, address), Square = true, Size = size, Label = named ? name : null };

    /// <summary>A text as plain words, for the parts that take words and not keys; the writer encodes them again.</summary>
    public static string Words(TextCatalog texts, string? lang, string key) => System.Net.WebUtility.HtmlDecode(System.Text.Encoding.UTF8.GetString(texts.For(lang).Get(key)));

    /// <summary>The words of a role in an app, never the raw word: an app with one role says only that the person has access; with several, <c>admin</c> and <c>user</c> have their own words and other names stand as the app says them.</summary>
    public static string RoleWords(TextCatalog texts, string? lang, IReadOnlyList<string> roles, string role) =>
        roles.Count < 2 ? Words(texts, lang, "persons.has_access")
        : role == Roles.Admin ? Words(texts, lang, "persons.approle.admin")
        : role == "user" ? Words(texts, lang, "persons.approle.user")
        : role;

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
