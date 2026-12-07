using Base.Web;

namespace JulOS.Hub;

/// <summary>The public addresses of the sign-in centre: the SAME as in the old JulOS, because every connected app has them in its settings (docs/ON-BASE.md step 3b), and the pages of the centre.</summary>
public static class IssuerPaths
{
    public const string Discovery = "/.well-known/openid-configuration";
    public const string Authorize = "/oidc/authorize", Token = "/oidc/token", Jwks = "/oidc/jwks", UserInfo = "/oidc/userinfo", EndSession = "/oidc/end-session";

    // pages of the centre (a person sees them)
    public const string Problem = "/oidc/problem", NoAccess = "/oidc/no-access", SignedOut = "/oidc/signed-out", EndSessionConfirm = "/oidc/end-session/confirm";

    /// <summary>
    /// The endpoints of the centre that are not pages, ALL of them (SEC-03), with the proof each one answers by. They lie OUTSIDE <c>/api</c> on purpose: an app without a session must reach them, and the paths are the ones the connected apps know. The base
    /// keeps such a list for its own doors (<c>RawDoors</c>) but has no way for an app to declare more, so this app keeps its own and a test (<c>IssuerDoorsTests</c>) compares it with what the host really maps (a question to the base chief chat, docs/DECISIONS.md decision 12).
    /// The proofs use the names of the base's nearest kind: <see cref="DoorProof.None"/> for what says nothing private; <see cref="DoorProof.State"/> for the two GETs a browser is sent to (authorize, end-session: the session cookie, the exact registered address and PKCE
    /// decide, and the effect is a code for the registered address or a sign-out the hint confirms); <see cref="DoorProof.Code"/> for the exchange (secret, one-time code, PKCE; wrong tries are counted per address); <see cref="DoorProof.Bearer"/> for userinfo (an access token).
    /// </summary>
    public static readonly IReadOnlyList<RawDoor> RawDoors =
    [
        new("GET", Discovery, DoorProof.None),
        new("GET", Jwks, DoorProof.None),
        new("GET", Authorize, DoorProof.State),
        new("POST", Token, DoorProof.Code),
        new("GET", UserInfo, DoorProof.Bearer),
        new("POST", UserInfo, DoorProof.Bearer),
        new("GET", EndSession, DoorProof.State),
    ];
}
