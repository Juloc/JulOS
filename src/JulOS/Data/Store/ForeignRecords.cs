using JulOS.Tools;

namespace JulOS.Store;

// The records of the docker app's door for foreign apps (decision 129, docs/STORE-LINK.md): the standard sign-in client of an app of another platform and its way to send messages to its people.

/// <summary>
/// The docker app registers a standard client for a foreign app (<c>POST /api/store/v1/oidc-client</c>): the connected app that passed the check of the door and what the body said. A path is null when the body does not name it (the default), an empty text when it says
/// "none". <see cref="Rotate"/>: a new secret and a new notify token for a client that exists (the secret of the repeat call is not given again, so this is the way back after a centre-side change).
/// </summary>
public sealed record ForeignAsk(Guid KeyId, string? App, string? Origin, string? Callback, string? SignedOut, string? Backchannel, bool Rotate = false, ForeignLook? Look = null, DoorRefusal? Bad = null);

/// <summary>
/// What the door read from the docker app's catalog BEFORE the service took its lock and its transaction (a slow call to another server never holds either): the entry of the app (null: the catalog does not have it), or <see cref="Failed"/> when the
/// docker app could not be asked. Null in the ask: the door had no reason to ask (the body is wrong, the service refuses it by its shape).
/// </summary>
public sealed record ForeignLook(DockerApp? Entry, bool Failed);

/// <summary>
/// What the docker app hands the app: the issuer, the inner address of JulOS (null without the setting), the client id, and the address where the app tells its messages. The secret and the notify token are given ONCE (null on a repeat call for the same app and origin: the docker
/// app keeps what it stored). This record never prints them.
/// </summary>
public sealed record ForeignDone(string Authority, string? InternalUrl, string ClientId, string? ClientSecret, string NotifyUrl, string? NotifyToken)
{
    private bool PrintMembers(System.Text.StringBuilder builder) { builder.Append("ClientId = ").Append(ClientId).Append(", secrets = ***"); return true; }
}

/// <summary>The docker app removes the client of a foreign app (<c>DELETE /api/store/v1/oidc-client?app=</c>).</summary>
public sealed record ForeignRemoveAsk(Guid KeyId, string? App);

/// <summary>Whether a client was there to remove (a repeat call answers false: it is idempotent).</summary>
public sealed record ForeignRemoved(bool Removed);

/// <summary>A foreign client as the roles round reads it: all it needs to ask the app and to change the client.</summary>
public sealed record ForeignClientRow(Guid Id, string ClientId, string Name, string Origin, string Callback, string? SignedOut, string? Backchannel, string Alg, string[] Roles, bool RolesFromApp);

/// <summary>The roles an app declared at its <c>/api</c>, for the client <see cref="Id"/>.</summary>
public sealed record ForeignRolesSet(Guid Id, string[] Roles);
