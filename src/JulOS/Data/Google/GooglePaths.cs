using Base.Web;

namespace JulOS.Google;

/// <summary>
/// The door the linked apps fetch the ONE Google client of JulOS from (decision 144, docs/STORE-LINK.md): <c>GET /api/apps/v1/google-client</c>. An own door (SEC-07, no cookie, no Origin): the bearer is the connect key of a LIVE link that holds the STRONG right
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

    /// <summary>The ONE address of a return that is the provider's name in the base (<c>/outside/google/callback</c>): the return address of a linked app is its origin and this path.</summary>
    public static string Callback(string origin) => origin.TrimEnd('/') + OutsidePaths.Callback(OutsideProviders.GoogleName);

    public static readonly IReadOnlyList<RawDoor> RawDoors = [new("GET", Path, DoorProof.Bearer)];
}
