using Base.Core;

namespace JulOS.Access;

// The records of the way people come into an app (decision 28). Nothing here holds a secret.

/// <summary>What the form of the registration of an app sends: the mode as a word and the default role (empty: the app's lowest role).</summary>
public sealed record RegistrationInput(Guid AppId, string? Mode, string? DefaultRole);

/// <summary>A person who asked for access to an app and waits for the owner.</summary>
public sealed record AppRequest(Guid AppId, Guid UserId, string Name, DateTimeOffset CreatedAt);

/// <summary>The owner gives a waiting person a role in the app (the form's choice) or turns them away.</summary>
public sealed record RequestDecision(Guid AppId, Guid UserId, string? Role);

/// <summary>An app a person may invite to, with the roles they may give in it: the owner every role the app offers, anybody else only the default role (and only in an app whose mode lets members invite and where they have a role themselves).</summary>
public sealed record InviteChoice(Guid AppId, string Name, IReadOnlyList<string> Roles)
{
    /// <summary>The role a tick in the invitation gives: the app's default role, else its lowest one.</summary>
    public string Default { get; init; } = "";

    /// <summary>The address the app opens at (its link or first return address), for its picture; null: none known.</summary>
    public string? Address { get; init; }
}

/// <summary>What the invitation page asks of the services first: the apps and roles the caller may give, and whether the caller is the owner (the owner's invitation is a step that asks "Really?", AUTH-15).</summary>
public sealed record InviteChoices(bool Owner, IReadOnlyList<InviteChoice> Apps);

/// <summary>A name and the roles per app (an app without an entry gets nothing). The owner may name any role the app offers; a member's entries must be the default role.</summary>
public sealed record InviteInput(string? Name, IReadOnlyList<(Guid AppId, string Role)> Roles);

/// <summary>An invitation was made: the link's token (shown once by the page), the name and when it ends.</summary>
public sealed record InviteMade(string Name, string Token, DateTimeOffset ExpiresAt)
{
    /// <summary>The person who was made, so the page can lead to them.</summary>
    public Guid PersonId { get; init; }
}

/// <summary>An app as the rules of access read it: its roles, whether it is on, its mode and the default role the owner chose (null: none chosen).</summary>
public sealed record AppAccess(Guid Id, string Name, string ClientId, string[] Roles, bool Enabled, string Registration, string? DefaultRole);

/// <summary>What is known of a person and an app when the person asks to come in (see <see cref="AccessStore.AskSql"/>): the app, whether the person has a role in it (the owner has one in every app), whether a request of theirs waits and when the owner last turned one away.</summary>
public sealed record AskFacts(AppAccess App, bool HasRole, bool Waiting, DateTimeOffset? RefusedAt);

/// <summary>Where a person stands who has no role in an app (<see cref="AskRules.State"/>): the app is not open to asking (or the person is in already), the person may ask, the request waits, or it was turned away less than 24 hours ago.</summary>
public enum AskState { Closed, CanAsk, Waiting, Refused }

/// <summary>What asking did: the role was given at once (mode open) or the request waits for the owner (mode approval).</summary>
public enum AskResult { Joined, Waiting }
/// <summary>The request of a person (<see cref="UserId"/>) to join an app (<see cref="AppId"/>).</summary>
public sealed record AppRequestKey(Guid AppId, Guid UserId);

/// <summary>A request to join an app that its owner was not told of yet: the app and the person (ids) and their names for the notice.</summary>
public sealed record RequestNoticeRow(Guid AppId, Guid UserId, string AppName, string Person);

/// <summary>What one round of the notice worker needs: the owner of the centre (null: nobody), their language, and up to <see cref="AccessStore.NoticeBatch"/> requests not announced yet, oldest first.</summary>
public sealed record RequestNotices(Guid? Owner, string? OwnerLang, IReadOnlyList<RequestNoticeRow> Requests);
