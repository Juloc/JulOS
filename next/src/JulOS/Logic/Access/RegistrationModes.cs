using Base.Accounts;

namespace JulOS.Access;

/// <summary>
/// The four modes of an app (decision 28; the owner's decisions of 7 December 2026) and the rules around them, pure. The words and their order are those of the base's <see cref="RegistrationMode"/> (invite, members, approval, open): each mode includes the ones before it.
/// The base has ONE mode for the installation; JulOS keeps one per app and gives the base the most open of them (<see cref="InstanceWord"/>), so the base's page and its checks stay out of the way and the hook decides per app (decision 29).
/// </summary>
public static class RegistrationModes
{
    public const string Admin = "admin";

    /// <summary>The word of a mode, or null when it is none of the four.</summary>
    public static string? Clean(string? word) => RegistrationWords.Parse(word) is { } m ? RegistrationWords.Of(m) : null;

    public static RegistrationMode Of(string word) => RegistrationWords.Parse(word) ?? RegistrationMode.Invite;

    /// <summary>Members may invite (mode members and up).</summary>
    public static bool MembersInvite(string word) => Of(word) >= RegistrationMode.Members;

    /// <summary>A stranger may come in by themselves (mode approval and open).</summary>
    public static bool Strangers(string word) => Of(word) >= RegistrationMode.Approval;

    /// <summary>
    /// The role a person gets who comes in by themselves or by a member's invitation: the one the owner chose when the app still offers it, else the app's lowest role, which is the LAST of its list (the list is written from the most to the least, as the form suggests:
    /// admin, member, viewer). The role <c>admin</c> is never one: it is the owner's. Null when the app offers nothing else; then nobody comes in by themselves.
    /// </summary>
    public static string? DefaultRole(IReadOnlyList<string> roles, string? chosen) =>
        chosen is not null && roles.Contains(chosen) && !IsAdmin(chosen) ? chosen : roles.LastOrDefault(r => !IsAdmin(r));

    public static bool IsAdmin(string role) => string.Equals(role, Admin, StringComparison.OrdinalIgnoreCase);

    /// <summary>
    /// What the base's setting <c>people.registration</c> must be for the apps there are: the base has to open what ANY app opens, and the hook says no for every app that does not. Members may invite: <c>members</c>; a stranger may come in (approval or open): <c>open</c>, never
    /// the base's own <c>approval</c>, because the base cannot tell one app from another and would keep every newcomer from signing in, while JulOS holds the one who waits with a request of its own (decision 29).
    /// </summary>
    public static string InstanceWord(IEnumerable<string> appModes)
    {
        var top = appModes.Select(Of).DefaultIfEmpty(RegistrationMode.Invite).Max();
        return top >= RegistrationMode.Approval ? RegistrationWords.Of(RegistrationMode.Open) : RegistrationWords.Of(top);
    }
}
