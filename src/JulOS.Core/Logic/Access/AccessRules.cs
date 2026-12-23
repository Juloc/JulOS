namespace JulOS.Access;

/// <summary>The rules of who may invite to which app with which role (decision 28), pure.</summary>
public static class AccessRules
{
    /// <summary>
    /// The owner may invite to every app that is on, with every role it offers. Anybody else only to an app that lets members invite (its mode is members, approval or open) and in which they have a role themselves, and only with the default role of the app. An app
    /// without a role a person may be given that way is no choice.
    /// </summary>
    public static InviteChoices Choices(bool owner, IEnumerable<ChoiceRow> apps) =>
        new(owner, [.. apps.Select(a => owner ? new InviteChoice(a.AppId, a.Name, a.Roles) { Default = RegistrationModes.DefaultRole(a.Roles, a.DefaultRole) ?? a.Roles.LastOrDefault() ?? "", Address = a.Address }
            : a.HasRole && RegistrationModes.MembersInvite(a.Mode) && RegistrationModes.DefaultRole(a.Roles, a.DefaultRole) is { } role ? new InviteChoice(a.AppId, a.Name, [role]) { Default = role, Address = a.Address } : null)
            .OfType<InviteChoice>().Where(c => c.Roles.Count > 0)]);

    /// <summary>The roles asked for that the caller may not give (an app that is no choice, a role that is not in it), or none. The list is one role per app: a second entry for the same app is refused too.</summary>
    public static bool Allowed(InviteChoices choices, IReadOnlyList<(Guid AppId, string Role)> wanted) =>
        wanted.Count > 0 && wanted.Select(w => w.AppId).Distinct().Count() == wanted.Count
        && wanted.All(w => choices.Apps.FirstOrDefault(a => a.AppId == w.AppId) is { } a && a.Roles.Contains(w.Role));
}
