using Base.Web;

namespace JulOS.Notify;

/// <summary>
/// The address of the door the base's <c>HubMessageFlusher</c> of every connected app calls (CONTRACT-04, decision 65): an own door (SEC-07, no cookie, no Origin), the bearer is the connect key of an app that holds the right <c>notify</c>. A test compares
/// <see cref="RawDoors"/> with what the host maps.
/// </summary>
public static class NotifyPaths
{
    public const string Path = "/api/apps/notify";

    /// <summary>The door of a foreign app (decision 129): the bearer is the notify token the docker app was given with the client, not a connect key. It lies under <see cref="Path"/>, which covers it as a door; its check is <c>ForeignNotifyCheck</c>.</summary>
    public const string Foreign = Path + "/v1/foreign";

    /// <summary>The largest body: a message is at most a few hundred characters; the limit of the old door.</summary>
    public const int BodyCap = 8 * 1024;

    public static readonly IReadOnlyList<RawDoor> RawDoors = [new("POST", Path, DoorProof.Bearer), new("POST", Foreign, DoorProof.Bearer)];
}
