using System.Text.Json;
using Base.Core;
using JulOS.Hub;

namespace JulOS.Tools;

// The records of the door for the AI app's tool calls (docs/ON-BASE.md step 4, decisions 22 to 27). Nothing here holds a value of a tool call but <see cref="ProposalValues"/>, which exists for one answer.

/// <summary>
/// What the AI app says in the body of <c>POST /api/tools/v1/statement</c> (docs/MCP.md of the AI app). Missing fields are null; the service checks each. The AI app never picks a mode, a person's id, a hash or a level: it names the person by <c>sub</c>,
/// the app by its address, the tool and the arguments, and the chat it came from (<see cref="Chat"/>: the derived id the AI app makes of its session, 1 to 64 characters, never the session itself).
/// </summary>
public sealed record StatementAsk(ToolCaller Caller, Guid? Sub, string? App, string? Kind, string? Tool, JsonElement? Arguments, bool? Outside, Guid? Proposal, string? Chat, bool? GoesOut = null);

/// <summary>
/// What the AI app says in the body of <c>POST /api/tools/v1/proposals</c>. <c>kind</c> is the kind of the client (agent or assistant) or <c>card</c>: the press of a suggestion card (decision 110), which comes with <see cref="Card"/>.
/// </summary>
public sealed record ProposeAsk(ToolCaller Caller, Guid? Sub, string? App, string? Kind, string? Tool, string? Title, string? Danger, JsonElement? Arguments, string? Preview, string? Reason, string? Chat, CardAsk? Card = null, bool GoesOut = false);

/// <summary>The press of a suggestion card: its id (used once per client) and when the person pressed it, as the AI app says. Missing or unreadable fields are null; the service checks them.</summary>
public sealed record CardAsk(string? Id, DateTimeOffset? ConfirmedAt);

/// <summary>A request of the AI app about one proposal of its own client: its state, the end, "gone", or the approved values.</summary>
public sealed record ProposalAsk(ToolCaller Caller, Guid Id, int Wait = 0, string? Code = null);

/// <summary>The AI app that asks (found by its key at the base's connect) and the client it names in the headers.</summary>
public sealed record ToolCaller(string AppOrigin, string ClientId, string ClientName);

/// <summary>A refusal of the door in the shape the AI app reads: the status, a stable code and an English text (never a value). It is an ANSWER, not an error: the service that made it may have written a history line that must stay.</summary>
public sealed record DoorRefusal(int Status, string Code, string Message, int? RetryAfter = null);

/// <summary>The answer of a door service that can refuse: the value, or the refusal.</summary>
public sealed record DoorAnswer<T>(T? Value, DoorRefusal? Refusal) where T : class
{
    public static DoorAnswer<T> Yes(T value) => new(value, null);
    public static DoorAnswer<T> No(DoorRefusal refusal) => new(null, refusal);
}

/// <summary>An app the AI app may name (<c>GET /api/tools/v1/apps</c>): the id the app has itself (<see cref="App"/>, the claim <c>app</c> of a statement), its name in the centre and its address.</summary>
public sealed record ToolAppEntry(string App, string Name, string Origin);

/// <summary>The answer of the list of the apps the AI app may name.</summary>
public sealed record ToolApps(IReadOnlyList<ToolAppEntry> Apps);

public sealed record StatementAnswer(string Statement, string Mode, DateTimeOffset ExpiresAt);
public sealed record ProposalMade(Guid Proposal, string State, bool Created, ProposalNotice? Notice = null);

/// <summary>What the person is told when a request is made (never part of the answer to the AI app): whose it is and which client asks for which tool in which app. Only for a request that was just made.</summary>
public sealed record ProposalNotice(Guid Person, string Client, string Tool, string App, string? Lang = null);
public sealed record ProposalState(string State, bool Gone, DateTimeOffset? DecidedAt, DateTimeOffset? UsableUntil, string? ResultCode);
public sealed record ProposalValues(string Tool, string Arguments);
public sealed record ProposalEnded(bool Done);

/// <summary>The chat the AI app says has ended (<c>POST /api/tools/v1/chats/end</c>), for the client that asks.</summary>
public sealed record ChatEndAsk(ToolCaller Caller, string? Chat);

/// <summary>A client the AI app reports (a row of <c>tool_clients</c>) with what it may do in each app. Never a key: a client has none.</summary>
public sealed record ToolClient(Guid Id, Guid UserId, string Name, string ViaClient, ClientKind Kind, bool Trusted, bool Active, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt, IReadOnlyDictionary<Guid, ClientLevel> Apps, bool Auto = false)
{
    /// <summary>What the client may do in an app: an explicit row wins (also an explicit <c>none</c> or <c>read</c>); no row is <see cref="ClientLevel.Propose"/> for an automatic client (decision 139), else none.</summary>
    public ClientLevel LevelIn(Guid appId) => Apps.TryGetValue(appId, out var level) ? level : Auto ? ClientLevel.Propose : ClientLevel.None;
}

/// <summary>A request for the person's approval as the lists show it (no values, no preview).</summary>
public sealed record Approval(Guid Id, string Client, string App, string Tool, string? Title, string Danger, string State, bool Gone, bool Chat, string? ResultCode, DateTimeOffset CreatedAt, DateTimeOffset? DecidedAt, DateTimeOffset? UsableUntil);

/// <summary>The sheet of one request: the values exactly as they will be sent (shown as text only), what the app and the agent said (relayed, unchecked), the fingerprint the buttons echo and what the person may choose.</summary>
public sealed record ApprovalSheet(Approval Approval, string Fingerprint, string? Values, string? Preview, string? Reason, ClientKind Kind, bool CanChat, bool CanSession = false);

public sealed record ApprovalList(IReadOnlyList<Approval> Open, IReadOnlyList<Approval> Recent, int ChatGrants);

/// <summary>What the person chooses on a request: the request, the fingerprint of the values the sheet showed (a changed request is refused) and, for a denial, whether to stop the client in this app too. WHICH choice (deny, once, for this chat) is the service the page calls, not a field.</summary>
public sealed record ApprovalChoice(Guid Id, string Fingerprint, bool Stop = false);

/// <summary>A "yes for this chat" (<see cref="Tool"/> null: all normal tools of the app) or "for this session" (<see cref="Tool"/>: that one dangerous tool) as the list shows it: who, which app, which chat (the first characters of its derived id), when it began, when it ends, how often it was used, and how it ended.</summary>
public sealed record ChatGrant(Guid Id, string Client, string App, string Chat, DateTimeOffset CreatedAt, DateTimeOffset ExpiresAt, DateTimeOffset? EndedAt, string? EndedBy, int Uses, DateTimeOffset? LastUsedAt, string? Tool = null)
{
    public Guid AppId { get; init; }

    public bool Active(DateTimeOffset now) => EndedAt is null && ExpiresAt > now;
}

public sealed record ChatGrantList(IReadOnlyList<ChatGrant> Grants);

/// <summary>A client of the person with the apps it has a row in (read or propose; an automatic client also its explicit none, and has propose in every other app: <see cref="Auto"/>). The apps it could be given a level in are the list's own <see cref="ClientList.Apps"/>.</summary>
public sealed record ClientRow(Guid Id, string Name, ClientKind Kind, bool Trusted, bool Active, DateTimeOffset? LastUsedAt, IReadOnlyList<ClientAppLevel> Apps, bool Auto = false);
public sealed record ClientAppLevel(Guid AppId, string AppName, ClientLevel Level);
public sealed record ClientAppChoice(Guid AppId, string Name);
public sealed record ClientList(IReadOnlyList<ClientRow> Clients, IReadOnlyList<ClientAppChoice> Apps);

/// <summary>The input of the level of a client in an app: <see cref="Level"/> is <c>none</c>, <c>read</c> or <c>propose</c>.</summary>
public sealed record ClientLevelInput(Guid ClientId, Guid AppId, string? Level);
public sealed record ClientTrustInput(Guid ClientId);

/// <summary>What the centre's page of the tools shows: the address of the AI app and, for each registered app, the address statements are for and its own id (from its link).</summary>
public sealed record ToolSetup(string? AiOrigin, IReadOnlyList<ToolSetupApp> Apps);
/// <summary>The address and the id come from the app's live link with the right <c>tools</c> (decision 32); both null: the app is not linked, so out of reach.</summary>
public sealed record ToolSetupApp(Guid AppId, string Name, string? Origin, string? ToolAppId);
public sealed record AiOriginInput(string? Origin);

/// <summary>The chat to end all grants of, or one grant.</summary>
public sealed record GrantEnd(Guid? Id);
