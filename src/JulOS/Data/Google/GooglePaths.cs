using Base.Web;

namespace JulOS.Google;

/// <summary>
/// The doors of the linked apps about the ONE Google client of JulOS (decisions 144 and 145, docs/STORE-LINK.md): <c>GET /api/apps/v1/google-client</c> fetches it, <c>POST /api/apps/v1/google-return</c> registers the start of a connect. Each an own door (SEC-07, no cookie, no Origin): the bearer is the connect key of a LIVE link that holds the STRONG right
/// <see cref="JulOS.Links.LinkRules.Google"/>. Any other key is refused: no key or a wrong or revoked one is 401, a live key without the right 403. A test compares <see cref="RawDoors"/> with what the host maps.
/// </summary>
public static class GooglePaths
{
    public const string Path = "/api/apps/v1/google-client";

    /// <summary>The door takes no body (a GET); this is only the limit the guard puts on one.</summary>
    public const int BodyCap = 1024;

    /// <summary>The most answers one link gets in an hour (<c>429</c> after that, counted for every call that passed the key and holds the right).</summary>
    public const int CallsPerHour = 30;

    public static readonly TimeSpan Hour = TimeSpan.FromHours(1);

    /// <summary>
    /// The door a linked app registers the start of a connect at (decision 145): the same key, the same right, the same 401 and 403 as <see cref="Path"/>.
    /// </summary>
    public const string ReturnPath = "/api/apps/v1/google-return";

    /// <summary>The body of a registration is two short values: 1 KB is far more than it needs.</summary>
    public const int ReturnBodyCap = 1024;

    /// <summary>The most starts one link registers in an hour (<c>429</c> after that, counted for every call that passed the key and holds the right).</summary>
    public const int StartsPerHour = 60;

    /// <summary>How long a registered start is good: the app answers <c>expiresIn</c> with it.</summary>
    public static readonly TimeSpan ReturnLife = TimeSpan.FromMinutes(10);

    public static readonly IReadOnlyList<RawDoor> ReturnDoors = [new("POST", ReturnPath, DoorProof.Bearer)];

    /// <summary>The door of a linked app that JulOS sends the order about the Google grant to (decision 146): the path under the app's registered origin.</summary>
    public const string AppGrantPath = "/api/auth/hub/google-grant";

    /// <summary>The most of an app's answer that is read.</summary>
    public const int GrantAnswerCap = 4096;

    /// <summary>
    /// Where Google sends the browser back to (decision 145): public, no session, no cookie. It lies outside <c>/api</c> and outside the page pipeline, so it is on the app's list of raw doors (<c>BaseAppOptions.RawDoors</c>); its proof is the one-time state.
    /// </summary>
    public const string CallbackPath = "/outside/google/callback";

    public static readonly IReadOnlyList<RawDoor> CallbackDoors = [new("GET", CallbackPath, DoorProof.None)];

    /// <summary>How often one address may come to the callback in a minute.</summary>
    public const int CallbacksPerMinute = 30;

    /// <summary>The ONE address of a return that is the provider's name in the base (<c>/outside/google/callback</c>): the return address of a linked app is its origin and this path.</summary>
    public static string Callback(string origin) => origin.TrimEnd('/') + CallbackPath;

    public static readonly IReadOnlyList<RawDoor> RawDoors = [new("GET", Path, DoorProof.Bearer)];
}
