using Base.Web;

namespace JulOS.Links;

/// <summary>
/// The door the AI app hands JulOS its key at (decision 113): <c>POST /api/ai/v1/handover</c>. An own door (SEC-07, no cookie, no Origin): the bearer is the connect key of the app that holds the right <see cref="LinkRules.AiHost"/> at the address that is the setting
/// <c>tools.ai_origin</c>. A test compares <see cref="RawDoors"/> with what the host maps.
/// </summary>
public static class AiPaths
{
    public const string Prefix = "/api/ai/v1";
    public const string Handover = Prefix + "/handover";

    /// <summary>The body is {"key":"..."}: a key of 20 to 200 characters needs far less than this.</summary>
    public const int BodyCap = 2048;

    public static readonly IReadOnlyList<RawDoor> RawDoors = [new("POST", Handover, DoorProof.Bearer)];
}
