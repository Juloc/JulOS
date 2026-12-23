namespace JulOS.People;

// The records of the people app (/persons): what the list and a person's page read. Nothing here holds a secret.

/// <summary>An app of the centre that is on, as the people app shows it: its address (null: none known, so no picture), the roles it offers and the role a person gets when nothing else is chosen.</summary>
public sealed record PersonApp(Guid Id, string Name, string? Address, IReadOnlyList<string> Roles, string DefaultRole);

/// <summary>The role of a person in an app: given (<c>oidc_roles</c>) or, for an invitation still open, the one it was made for.</summary>
public sealed record PersonRole(Guid UserId, Guid AppId, string Role);

/// <summary>A person waiting for the owner to let them into an app; <see cref="Lang"/> is their language (null: none chosen), for the notice that tells them the answer.</summary>
public sealed record WaitingRequest(Guid AppId, Guid UserId, string AppName, string Person, DateTimeOffset At, string? Lang);

/// <summary>Everything about apps and requests the list needs beside the base's list of the people: the pinned owner, the apps that are on, the roles (given and invited) and the waiting requests, oldest first.</summary>
public sealed record PeopleAccess(Guid? Owner, IReadOnlyList<PersonApp> Apps, IReadOnlyList<PersonRole> Roles, IReadOnlyList<PersonRole> Invited, IReadOnlyList<WaitingRequest> Requests);

/// <summary>A signed-in device of a person: the browser's words, the address it was last seen from and when.</summary>
public sealed record PersonDevice(Guid Id, string? UserAgent, string? Ip, DateTimeOffset LastSeen);

/// <summary>How a person signs in: a password of theirs, how many passkeys, an authenticator, or an outside provider.</summary>
public sealed record SignInFacts(bool Password, int Passkeys, bool Authenticator, bool Outside);

/// <summary>The part of a person's page that JulOS knows: the owner, the apps that are on, the person's roles (given and invited), their devices and how they sign in.</summary>
public sealed record PersonAccess(Guid? Owner, IReadOnlyList<PersonApp> Apps, IReadOnlyList<PersonRole> Roles, IReadOnlyList<PersonRole> Invited, IReadOnlyList<PersonDevice> Devices, SignInFacts SignIn);

/// <summary>A device to sign out, or (null) every device of the person except the one the caller uses.</summary>
public sealed record SignOutDevices(Guid Person, Guid? Session);

/// <summary>Takes the answer to a request back: the request waits again; <see cref="WasAllowed"/> says the role it got is taken away too.</summary>
public sealed record ReopenRequest(Guid AppId, Guid UserId, bool WasAllowed);
