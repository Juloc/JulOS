using Base.Core;

namespace JulOS.Hub;

// The records of the administration of the sign-in centre (docs/ON-BASE.md step 3c). Nothing here holds the hash of a secret or a private key: the pages are written from these.

/// <summary>A registered app as the administration shows it (no secret, not even its hash). <see cref="Sessions"/> is how many sessions of JulOS it holds a token for now.</summary>
public sealed record AppView(Guid Id, string Name, string ClientId, string[] RedirectUris, string[] PostLogoutUris, string? BackchannelUri, string[] Roles, bool Enabled,
    DateTimeOffset CreatedAt, DateTimeOffset SecretChangedAt, bool BackchannelPrivate, int Sessions, string Registration = "invite", string? DefaultRole = null);

/// <summary>An active person who may be given a role in an app. <see cref="Owner"/>: the owner has <c>admin</c> in every app and is given nothing. <see cref="Admin"/>: an administrator of JulOS (who may become the owner).</summary>
public sealed record AppPerson(Guid Id, string Name, bool Owner, bool Admin = false);

/// <summary>A role of a person in an app (a row of <c>oidc_roles</c>).</summary>
public sealed record AppAssignment(Guid AppId, Guid UserId, string Role);

/// <summary>A signing key as the administration lists it: its id and age, never a part of the key.</summary>
public sealed record KeyView(string Kid, DateTimeOffset CreatedAt, DateTimeOffset? RetiredAt);

/// <summary>The whole start page of the administration, read in one batch: the apps, the signing keys, the address, who is the owner, and whether the centre can work.</summary>
public sealed record CentreView(bool Ready, bool KeyProblem, string? Issuer, string? OwnerName, IReadOnlyList<AppView> Apps, IReadOnlyList<KeyView> Keys);

/// <summary>One app with the people who may be given a role in it and the roles they have (<see cref="People"/> are the active people, the owner first), and the people who asked for access and wait (<see cref="Requests"/>, decision 28).</summary>
public sealed record AppDetail(AppView App, IReadOnlyList<AppPerson> People, IReadOnlyList<AppAssignment> Assignments, IReadOnlyList<JulOS.Access.AppRequest> Requests, JulOS.Links.LinkView? Link = null);

/// <summary>What the form of an app sends, as it was typed: the addresses one per line (or blank separated), the roles separated by a blank, a comma or a semicolon.</summary>
public sealed record AppInput(string? Name, string? RedirectUris, string? PostLogoutUris, string? BackchannelUri, string? Roles, bool BackchannelPrivate);

/// <summary>The id of an app and what the form changes about it.</summary>
public sealed record AppChange(Guid AppId, AppInput Input);

/// <summary>An app was registered: its row and the secret in the clear, which exists only in this answer (it is shown once and stored only as a hash).</summary>
public sealed record AppRegistered(Guid Id, string Name, string ClientId, string Secret);

/// <summary>A new secret for an app, in the clear, shown once.</summary>
public sealed record AppSecret(Guid Id, string Name, string ClientId, string Secret);

public sealed record AppEnabled(Guid AppId, bool Enabled);

/// <summary>The role of one person in one app; <see cref="Role"/> null takes it away (no access).</summary>
public sealed record AppRoleInput(Guid AppId, Guid UserId, string? Role);

/// <summary>A new address for the centre; null or empty puts back "not set".</summary>
public sealed record AddressInput(string? Issuer);

public sealed record KeyRotated(string Kid);

/// <summary>What the door of the statements asks the centre to sign for ONE tool call (all of it decided by the door from JulOS's own records, never taken from the AI app): see <see cref="ToolStatementClaims"/>.</summary>
public sealed record ToolStatementRequest(Guid Sub, string Audience, string Azp, string ClientId, string ClientName, string Tool, string Args, ToolMode Mode, string? Chat = null, string? ForApp = null, DateTimeOffset? ChatEnds = null, bool Card = false);

/// <summary>A signed statement and when it ends.</summary>
public sealed record ToolStatement(string Jwt, ToolMode Mode, DateTimeOffset ExpiresAt);
