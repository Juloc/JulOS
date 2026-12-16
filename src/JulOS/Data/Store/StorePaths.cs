using Base.Web;

namespace JulOS.Store;

/// <summary>
/// The own door of the docker app's MCP tools at JulOS (decision 119): <c>POST /api/store/v1/link-code</c> gives an install code for an app, <c>GET /api/store/v1/link-state?origin=</c> says whether an origin is linked; <c>POST</c> and <c>DELETE /api/store/v1/oidc-client</c>
/// make and remove the sign-in client of a foreign app (decision 129). An own door (SEC-07, no cookie, no Origin): the bearer is the
/// connect key of a live link that holds the right <see cref="JulOS.Links.LinkRules.Install"/> AND whose address is the setting <c>store.dockerapp_origin</c>. A test compares <see cref="RawDoors"/> with what the host maps.
/// </summary>
public static class StorePaths
{
    public const string Prefix = "/api/store/v1";
    public const string LinkCode = Prefix + "/link-code", LinkState = Prefix + "/link-state", OidcClient = Prefix + "/oidc-client";

    /// <summary>The body is {"app","origin","label"?}: an app id, an address and a short name need far less than this.</summary>
    public const int BodyCap = 2048;

    /// <summary>The most calls of the door one key may make in an hour (every call that passed the check of the door is a line in the history; the line is the count).</summary>
    public const int CodesPerHour = 30, StatesPerHour = 120, ClientsPerHour = 30;

    public static readonly IReadOnlyList<RawDoor> RawDoors = [new("POST", LinkCode, DoorProof.Bearer), new("GET", LinkState, DoorProof.Bearer), new("POST", OidcClient, DoorProof.Bearer), new("DELETE", OidcClient, DoorProof.Bearer)];
}
