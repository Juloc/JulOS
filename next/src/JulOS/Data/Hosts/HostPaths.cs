using Base.Web;

namespace JulOS.Hosts;

/// <summary>
/// The addresses of the machines part (docs/HOSTS.md). The agent's three doors are the SAME paths as in the old JulOS, because the installed agents have them built in (and the installer script too): enrolment, the link (a WebSocket) and the files.
/// The link and the enrolment lie under an own door <see cref="AgentPrefix"/> (SEC-07: no cookie, no Origin; the proof is the one-time code or the token, checked by the service); the files are public (a raw door of the app, <see cref="FileDoors"/>, like the doors of the centre).
/// The door for apps is <see cref="AppPrefix"/> (decision 56). A test compares each list with what the host maps.
/// </summary>
public static class HostPaths
{
    public const string AgentPrefix = "/api/agent-link";
    public const string Link = AgentPrefix, Enroll = AgentPrefix + "/enroll";
    public const string FilePattern = "/agent-files/{name}";

    public const string AppPrefix = "/api/hosts/v1";

    /// <summary>The door that forwards an app's request to the agent of one machine (decision 57): <c>POST /api/agent/v1/hosts/{hostId}/request</c>.</summary>
    public const string ForwardPrefix = "/api/agent/v1", ForwardPattern = ForwardPrefix + "/hosts/{hostId}/request";

    /// <summary>The agent's doors under the own door: the enrolment answers to a one-time code, the link to the agent's token (as a Bearer header, never in the address).</summary>
    public static readonly IReadOnlyList<RawDoor> AgentDoors =
    [
        new("POST", Enroll, DoorProof.Code),
        new("GET", Link, DoorProof.Bearer),
    ];

    /// <summary>The files an installing agent downloads: public, a kind of door that says nothing private (the sources of the agent are public like the rest of this repository). The list is part of <c>BaseAppOptions.RawDoors</c>.</summary>
    public static readonly IReadOnlyList<RawDoor> FileDoors = [new("GET", FilePattern, DoorProof.None)];

    /// <summary>The door for apps with the right <c>hosts</c> (the key of a connected app as a Bearer, the person in the header <see cref="JulOS.Hub.PersonSubs.Header"/>).</summary>
    public static readonly IReadOnlyList<RawDoor> AppDoors = [new("GET", AppPrefix, DoorProof.Bearer)];

    public static readonly IReadOnlyList<RawDoor> ForwardDoors = [new("POST", ForwardPattern, DoorProof.Bearer)];
}
