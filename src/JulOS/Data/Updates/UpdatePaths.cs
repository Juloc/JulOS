using Base.Web;

namespace JulOS.Updates;

/// <summary>The addresses of the updates door for connected apps (docs/UPDATES-DOOR.md): the key of an app with the right <c>updates</c> as a Bearer, the person in <c>X-JulOS-Person</c>. A test compares the list with what the host maps.</summary>
public static class UpdatePaths
{
    public const string Prefix = "/api/updates/v1", Start = Prefix + "/start", JobPattern = Prefix + "/jobs/{jobId}";

    /// <summary>The body of a start is one small object.</summary>
    public const int BodyCap = 1024;

    /// <summary>The most starts one key may ask in an hour (<c>429</c> after that, counted for every call that passed the key).</summary>
    public const int StartsPerHour = 30;

    public static readonly IReadOnlyList<RawDoor> Doors = [new("GET", Prefix, DoorProof.Bearer), new("POST", Start, DoorProof.Bearer), new("GET", JobPattern, DoorProof.Bearer)];
}
