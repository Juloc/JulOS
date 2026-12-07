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
public sealed record InviteChoice(Guid AppId, string Name, IReadOnlyList<string> Roles);

/// <summary>What the invitation page asks of the services first: the apps and roles the caller may give, and whether the caller is the owner (the owner's invitation is a step that asks for a proof, AUTH-15).</summary>
public sealed record InviteChoices(bool Owner, IReadOnlyList<InviteChoice> Apps);

/// <summary>A name and the roles per app (an app without an entry gets nothing). The owner may name any role the app offers; a member's entries must be the default role.</summary>
public sealed record InviteInput(string? Name, IReadOnlyList<(Guid AppId, string Role)> Roles);

/// <summary>An invitation was made: the link's token (shown once by the page), the name and when it ends.</summary>
public sealed record InviteMade(string Name, string Token, DateTimeOffset ExpiresAt);

/// <summary>An app a person has a role in, for the start page; a request that waits, for the same.</summary>
public sealed record MyApp(Guid AppId, string Name, string Role);

public sealed record MyRequest(Guid AppId, string Name);

/// <summary>What the start page shows of the person: their apps, their requests that wait, and whether they may invite anybody (the page shows the link then).</summary>
public sealed record StartView(IReadOnlyList<MyApp> Apps, IReadOnlyList<MyRequest> Requests, bool CanInvite);

/// <summary>An app as the rules of access read it: its roles, whether it is on, its mode and the default role the owner chose (null: none chosen).</summary>
public sealed record AppAccess(Guid Id, string Name, string ClientId, string[] Roles, bool Enabled, string Registration, string? DefaultRole);
