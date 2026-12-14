using Base.Web;

namespace JulOS.Tools;

/// <summary>
/// The addresses of the door for the AI app's tool calls: the SAME as in the old JulOS, because the AI app has them (docs/TOOL-STATEMENTS.md, the client <c>JulosStatements</c> of the AI app). They lie under the own door <see cref="Prefix"/> of the app
/// (<c>BaseAppOptions.Doors</c>, SEC-07): no cookie, no origin, the key of the AI app is the proof. Every one is on this list and a test compares it with what the host maps (<c>ToolDoorTests</c>, like <c>IssuerDoorsTests</c>).
/// </summary>
public static class ToolPaths
{
    public const string Prefix = "/api/tools/v1";
    public const string Statement = Prefix + "/statement", Proposals = Prefix + "/proposals";
    public const string Proposal = Proposals + "/{id:guid}", ProposalEnd = Proposal + "/end", ProposalGone = Proposal + "/gone", ProposalValues = Proposal + "/values", ChatEnd = Prefix + "/chats/end";

    /// <summary>The apps the AI app may name (decision 113): the list the owner needed a hand step for before.</summary>
    public const string Apps = Prefix + "/apps";

    /// <summary>The endpoints of the door, ALL of them (SEC-03), each answering by the bearer key of the AI app (<see cref="DoorProof.Bearer"/>: the connect key with the scope <c>tools</c> of the app whose address is the setting <see cref="ToolSettings.AiKey"/>).</summary>
    public static readonly IReadOnlyList<RawDoor> RawDoors =
    [
        new("POST", Statement, DoorProof.Bearer),
        new("POST", Proposals, DoorProof.Bearer),
        new("GET", Proposal, DoorProof.Bearer),
        new("POST", ProposalEnd, DoorProof.Bearer),
        new("POST", ProposalGone, DoorProof.Bearer),
        new("POST", ProposalValues, DoorProof.Bearer),
        new("POST", ChatEnd, DoorProof.Bearer),
        new("GET", Apps, DoorProof.Bearer),
    ];
}
