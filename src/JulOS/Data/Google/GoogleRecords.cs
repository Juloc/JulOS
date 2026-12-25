namespace JulOS.Google;

/// <summary>
/// What the owner's form posts: the pasted client file (Google's JSON, the "web" part) OR the client id and the secret typed, and the return addresses one per line. The secret is in it: it never gets into a text
/// (<see cref="ToString"/> says only the type), so no log of a call, an error or a history line can carry it.
/// </summary>
public sealed record GoogleSaveInput(string ClientJson, string ClientId, string ClientSecret, string RedirectUris)
{
    public override string ToString() => nameof(GoogleSaveInput);
}

/// <summary>How one app stands to Google on the owner's page: it uses it, it can be given it with one tap, or JulOS cannot reach it (installed, but not connected through the store).</summary>
public enum GoogleUse { Uses, Missing, Unreachable }

/// <summary>
/// One app on the owner's Google page: the catalog id (null for a linked app the catalog does not know), its name (and the names per language), the address it is opened at (null when JulOS holds none) and whether the docker app has a picture of it.
/// </summary>
public sealed record GoogleApp(string? Id, string Name, JulOS.Store.AppSummary? Labels, string? OpenAt, bool HasIcon, GoogleUse Use);

/// <summary>
/// The client as the owner's page sees it: the id and whether a secret is stored (never the secret), the version, the addresses the client lists, the ONE return address to enter at Google (<see cref="Address"/>: JulOS's public address and the callback,
/// null while JulOS has no public address) and whether the client lists it, the apps that use or can use it and whether the docker app answered (<see cref="StoreAway"/>: then only the apps that use it already are known) and the ids of every installed app (<see cref="Installed"/>), for the interfaces to switch on.
/// </summary>
public sealed record GoogleView(string? ClientId, bool SecretSet, int Version, DateTimeOffset? UpdatedAt, IReadOnlyList<string> RedirectUris, string? Address, bool Listed, IReadOnlyList<GoogleApp> Apps, bool StoreAway = false, IReadOnlyList<string>? Installed = null);

/// <summary>The door's question: the id of the link whose key passed the check.</summary>
public sealed record GoogleAsk(Guid KeyId);

/// <summary>The door's answer, the client with its secret. The secret never gets into a text (<see cref="ToString"/> says only the type).</summary>
public sealed record GoogleClientDone(string ClientId, string ClientSecret, int Version)
{
    public override string ToString() => nameof(GoogleClientDone);
}

/// <summary>A start of a connect an app registers: the link whose key passed the check, and the two fields of the body (the origin as sent, the SHA-256 of the state).</summary>
public sealed record GoogleStartAsk(Guid KeyId, string Origin, string StateHash)
{
    public override string ToString() => nameof(GoogleStartAsk);
}

/// <summary>A linked app with the right google as the order about the grant needs it: the link, its name and registered origin, the client id of its sign-in client (null: it has none and cannot be asked), the algorithm and the tick "on the local network" of that client.</summary>
public sealed record GoogleTarget(Guid LinkId, string Name, string Origin, string? ClientId, string Alg, bool AllowPrivate);

/// <summary>
/// One linked app and its answer: <c>Yes</c> is the app's <c>connected</c> (status) or <c>revoked</c> (revoke); null means it was not reached, or could not be asked. <c>Asked</c> false: the app has no
/// sign-in client, so it cannot hold a connection under the person's id and was not asked.
/// </summary>
public sealed record GoogleReply(string Name, string Origin, bool? Yes, bool Asked = true);

/// <summary>The apps with the right google and their answers, in the order of their names. <c>Unnamed</c>: an app that was not reached is left out because the person has no role in it; that there is one is said, never which.</summary>
public sealed record GoogleRound(IReadOnlyList<GoogleReply> Apps, bool Unnamed = false);

/// <summary>The row the callback takes, by the hash of the state.</summary>
public sealed record GoogleTakeAsk(string StateHash)
{
    public override string ToString() => nameof(GoogleTakeAsk);
}

/// <summary>Where the browser goes on to (the registered origin of the app), or null: no row, or its link is gone or has lost the right.</summary>
public sealed record GoogleTaken(string? Origin);

/// <summary>The answer of a registration: the ONE address Google sends the browser to and how long the start is good, in seconds.</summary>
public sealed record GoogleStartDone(string RedirectUri, int ExpiresIn);
