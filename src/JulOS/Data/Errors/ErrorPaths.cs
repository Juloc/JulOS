using Base.Web;

namespace JulOS.Errors;

/// <summary>
/// The door the apps of the family send their own error reports to (decision 132, docs/STORE-LINK.md): <c>POST /api/apps/errors</c>. An own door (SEC-07, no cookie, no Origin): the bearer is the connect key of a LIVE link that holds the plain right <c>report</c>
/// (<see cref="JulOS.Links.LinkRules.Report"/>), the body is at most <see cref="BodyCap"/>. A test compares <see cref="RawDoors"/> with what the host maps.
/// </summary>
public static class ErrorPaths
{
    public const string Path = "/api/apps/errors";

    /// <summary>The largest body: 50 reports of at most 20 frames of 300 characters fit in it.</summary>
    public const int BodyCap = 64 * 1024;

    /// <summary>The most reports one call takes (the rest are dropped and counted) and the most calls of one link in an hour (<c>429</c> after that).</summary>
    public const int MaxReports = 50, CallsPerHour = 120;

    /// <summary>The most groups one app keeps (when it is full the oldest <c>last_seen</c> goes) and how long a group not seen again stays (the daily sweep).</summary>
    public const int MaxGroups = 500;

    /// <summary>The groups of the owner's list on one page.</summary>
    public const int PageSize = 25;
    public static readonly TimeSpan Retention = TimeSpan.FromDays(30), Hour = TimeSpan.FromHours(1);

    public static readonly IReadOnlyList<RawDoor> RawDoors = [new("POST", Path, DoorProof.Bearer)];
}
