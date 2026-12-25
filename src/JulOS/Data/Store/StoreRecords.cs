namespace JulOS.Store;

// The records of the store (docs/ON-BASE.md step 4, S4, decisions 37 to 40). Nothing here holds a key; the install code lives only in <see cref="DockerHubLink"/>, for the one call that hands it to the docker app, and never prints.

// ---- what the docker app says (docs/INSTALL-CONTRACT.md of the docker app, section 1) ----

/// <summary>
/// An app of the docker app's catalog that can be installed, as its list shows it. <see cref="System"/> is null when the docker app is older and does not say (<see cref="StoreRules.IsSystem"/>). <see cref="Leftover"/>: the app is not installed but a record of it is left
/// (stack or data found, not running). <see cref="HubScopes"/>: the hub rights the app declares it needs (each <c>^[a-z]{2,20}$</c>, at most 8; null: none declared); what JulOS gives of them is <see cref="StoreRules.RightsFor"/>. <see cref="Address"/>: the host name an installed stack has of its own (the docker app's optional <c>address</c>, read as a host; null when it says none). <see cref="Foreign"/>: the app is of another platform, not of the app family (the optional <c>foreign</c>, read as true only for the JSON <c>true</c>): it signs in with a standard client. The optional media and facts of the entry (all read tolerantly, a wrong one is none): <see cref="HasIcon"/> (<c>iconUrl</c> is the door's icon of this app), <see cref="Shots"/> (at most <see cref="StoreRules.MaxShots"/>), <see cref="Category"/> (text), <see cref="Homepage"/> (https only), <see cref="Path"/> (starts with "/", a clean path) and <see cref="DockerAccess"/> (the app mounts the Docker socket: the only case in which the page says it gets access to Docker).
/// </summary>
public sealed record DockerApp(string Id, string Label, string? Version, bool Installed, bool Database, string Reach, bool Protected, int ExceptionCount, string? Blocked, bool? System = null, AppSummary? Summary = null, string? Symbol = null,
    bool Leftover = false, IReadOnlyList<string>? HubScopes = null, string? Address = null, bool Foreign = false,
    bool HasIcon = false, IReadOnlyList<AppShot>? Shots = null, string? Category = null, string? Homepage = null, string? Path = null, bool DockerAccess = false, string? RunningVersion = null, AppAbout? About = null)
{
    /// <summary>The docker app keeps what a person changed in the stack file when it renews this app (its <c>renewKeeps</c>, read as true only for the JSON <c>true</c>). False or not said: a renew writes the file anew from the recipe, so JulOS starts none.</summary>
    public bool RenewKeeps { get; init; }

    /// <summary>The name per language (<c>labels</c>), only ever shown; <see cref="Label"/> is the plain one.</summary>
    public AppSummary? Labels { get; init; }
}

/// <summary>
/// What the docker app may say about an app beyond what the list needs (decision 149, docs/STORE-LINK.md "What the store reads"). Every field is optional: a missing, odd or over-long one is null (or cut) and the page simply leaves it out, never a guess.
/// <see cref="RunningVersion"/>: the version that runs here. <see cref="Source"/> and <see cref="SourceUrl"/>: the name and the https address of the source an app of a source came from (they make a source's own department). <see cref="Description"/>, <see cref="Features"/> and
/// <see cref="Notes"/> (what is new in the version) are words of the data, shown as text. <see cref="AddedAt"/> and <see cref="UpdatedAt"/>: since when the app is in the store and when its newest version came.
/// </summary>
public sealed record AppAbout(string? RunningVersion = null, string? Source = null, string? SourceUrl = null, AppSummary? Description = null, IReadOnlyList<AppSummary>? Features = null, AppSummary? Notes = null, DateTimeOffset? AddedAt = null, DateTimeOffset? UpdatedAt = null);

/// <summary>One screenshot of an app's entry: its number at the docker app (0 to <see cref="StoreRules.MaxShots"/> - 1, the end of the address it sent) and its caption, which is only ever shown as text. The address itself is never kept: the browser gets JulOS's own (<see cref="StoreRules.MediaPath"/>).</summary>
public sealed record AppShot(int N, string? Caption);

/// <summary>An image as the docker app's door gave it, after the checks of JulOS (<see cref="StoreRules.ImageType"/>, at most <see cref="StoreRules.MaxImageBytes"/>): its bytes, its type, and the ETag the docker app sent (null when it sent none).</summary>
public sealed record DockerImage(byte[] Bytes, string ContentType, string? ETag);

/// <summary>The one sentence about an app in the languages the docker app sent (each 1 to 120 characters; at least one is set). <see cref="For"/> picks the person's language, else the other one.</summary>
public sealed record AppSummary(string? De, string? En)
{
    public string? For(string language) => language == "de" ? De ?? En : En ?? De;
}

public sealed record DockerCatalog(IReadOnlyList<DockerApp> Apps, string State, bool CaddyConnected, bool DatabaseConfigured);

/// <summary>Caddy's proposal for the address of an app, with the defaults of the catalog entry.</summary>
public sealed record DockerProposal(string Host, string Label, string Domain, string Reach, bool Protected);

public sealed record DockerStep(string Key, string State, string? Detail);

/// <summary>What a job waits for a person to say (at the docker app): <c>exceptions</c> or <c>address</c>.</summary>
public sealed record DockerQuestion(string Key, string? Host, string? Label);

/// <summary>A job of the docker app as <c>GET /installs/{id}</c> shows it. <see cref="Outcome"/> is null while it runs.</summary>
public sealed record DockerJob(string Id, string Kind, string App, bool Replace, IReadOnlyList<DockerStep> Steps, string? Outcome, string? Address, string? AddressState, IReadOnlyList<string> Warnings, DockerQuestion? Question, string? AnswerHref, IReadOnlyList<string>? Kept = null, int? Percent = null, AppSummary? Reason = null);

/// <summary>The link to the hub that goes into a new app's <c>install.json</c>. The code is a secret: written once at the docker app and nowhere else, so this record never prints it.</summary>
public sealed record DockerHubLink(string Hub, string Code, string? HubInner)
{
    private bool PrintMembers(System.Text.StringBuilder builder) { builder.Append("Hub = ").Append(Hub).Append(", Code = ***"); return true; }
}

/// <summary>The body of <c>POST /installs</c>. <see cref="Connect"/>: <c>connect: true</c>, link an app that runs in place (a job of kind <c>connect</c>; the contract refuses it with <see cref="Replace"/>).</summary>
public sealed record DockerStart(string App, string? Host, string? Reach, bool? Protected, DockerHubLink? HubLink, bool Replace, bool Connect = false);

// ---- the sources of apps (decision 156) ----

/// <summary>A source as the docker app lists it: <see cref="Failed"/> when its last fetch did not work, <see cref="Apps"/> the number of apps it lists. Words of the docker app, only ever shown as text.</summary>
public sealed record StoreSource(Guid Id, string Name, string Url, bool Failed, int Apps);

/// <summary>What a person types to add a source. The token (only for a private one) goes to the docker app once: it is never stored, logged or written back, so this record never prints it.</summary>
public sealed record SourceInput(string Name, string Url, string? Branch, string? Folder, string? Token)
{
    private bool PrintMembers(System.Text.StringBuilder builder) { builder.Append("Name = ").Append(Name).Append(", Token = ***"); return true; }
}

// ---- what the store's pages show ----

/// <summary>One install, reinstall or uninstall as the store keeps it (a row of <c>store_installs</c>).</summary>
public sealed record InstallRow(Guid Id, string Kind, string App, string Label, string? Host, string? Origin, string? Reach, bool Protected, string State, string? Outcome, string? Address, string? AddressState,
    string? Question, string? AnswerHref, IReadOnlyList<DockerStep> Steps, IReadOnlyList<string> Warnings, DateTimeOffset StartedAt, DateTimeOffset? FinishedAt, IReadOnlyList<string>? Rights = null, IReadOnlyList<string>? Kept = null, string? Version = null, string? WasVersion = null, int? Percent = null, AppSummary? Reason = null)
{
    /// <summary>The reason of a failed job in the language of the page (set by the page, <c>StoreWords.In</c>); null: the docker app named none, the page says its own sentence.</summary>
    public string? Why { get; init; }
}

/// <summary>An app of the list: the catalog's entry and what JulOS knows of it (its last install here, and whether the app is linked now).</summary>
public sealed record StoreApp(string Id, string Label, string? Version, bool Installed, bool Linked, string Reach, bool Protected, int ExceptionCount, string? Blocked, bool Database, Guid? LastInstall, string? LastState, bool System = false,
    AppSummary? Summary = null, string? Symbol = null, string? OpenAt = null, bool Leftover = false, IReadOnlyList<string>? Rights = null, IReadOnlyList<string>? Grant = null, bool Foreign = false, bool HasIcon = false,
    IReadOnlyList<AppShot>? Shots = null, string? Category = null, string? Homepage = null, bool DockerAccess = false, AppAbout? About = null)
{
    /// <summary>The docker app's <c>renewKeeps</c> of this very read; false: no "Update" and no "Repair".</summary>
    public bool RenewKeeps { get; init; }

    /// <summary>How the last job ended.</summary>
    public string? LastOutcome { get; init; }

    /// <summary>The name per language (<see cref="DockerApp.Labels"/>).</summary>
    public AppSummary? Labels { get; init; }
}

/// <summary>The store's page: what is set, whether the docker app answers, its catalog and the installs of the last days. <see cref="Problem"/> is a code of the connection (<c>docker_off</c>, <c>docker_not_connected</c>, <c>docker_unreachable</c>, ...).</summary>
public sealed record StoreView(string? DockerOrigin, string? HubInner, string? Problem, string? State, bool CaddyConnected, bool DatabaseConfigured, IReadOnlyList<StoreApp> Apps, IReadOnlyList<InstallRow> Recent,
    IReadOnlyList<InstallRow>? Running = null, IReadOnlyList<string>? Waiting = null, string DefaultAccess = StoreAccess.Protected)
{
    /// <summary>The apps of the running "Update all" and the refused starts (<see cref="StoreMemory"/>), for the keys.</summary>
    public IReadOnlyList<string>? Batch { get; init; }
    public IReadOnlyDictionary<string, string>? Refused { get; init; }
    public DateTimeOffset Now { get; init; }
}

/// <summary><see cref="Connect"/>: the page of Connect asks, so the address proposed is the one the app has already.</summary>
public sealed record ProposeInput(string App, bool Connect = false);

/// <summary>What the page of one app's install or connect shows: the entry, the proposal of the address, and what it will give the app (<see cref="Rights"/>, the rights of <see cref="StoreRules.RightsFor"/>; <see cref="Linked"/>: a live link names the app already; <see cref="Leftover"/>: only a record of it is left). <see cref="Problem"/> is a code of Caddy (the address could not be proposed), the page still lets the owner type one; <see cref="Open"/> false: the docker app could not be asked at all (the code is the problem), the page shows only that.</summary>
public sealed record ProposalView(string App, string Label, string Host, string Domain, string Reach, bool Protected, string? Problem, bool Installed, string? Blocked, int ExceptionCount, bool Database, bool DatabaseConfigured, bool AiOn, bool Open = true, bool System = false,
    IReadOnlyList<string>? Rights = null, bool Linked = false, bool Leftover = false, bool Foreign = false, bool NoPage = false, string? OpenAt = null,
    bool HasIcon = false, IReadOnlyList<AppShot>? Shots = null, string? Category = null, string? Homepage = null, bool DockerAccess = false,
    string? Version = null, AppSummary? Summary = null, AppAbout? About = null, IReadOnlyList<string>? Grant = null, IReadOnlyList<InstallRow>? History = null, string? DockerOrigin = null, string DefaultAccess = StoreAccess.Protected)
{
    public bool RenewKeeps { get; init; }

    /// <summary>The name per language (<see cref="DockerApp.Labels"/>).</summary>
    public AppSummary? Labels { get; init; }
}

/// <summary>The owner's confirmation of one install: the app, the address (edited or not) and how it is reached. <see cref="NoPage"/>: the page said the foreign app has no web page (decision 141): it is started with no address and no proposal is asked.</summary>
/// <summary><see cref="Host"/> null: the tile's one tap, the address and the reach are the proposal (the app's own address for a connect); a typed host (also an empty one) is checked as it stands.</summary>
public sealed record InstallInput(string App, string? Host, string? Reach, bool Protected, bool ReplaceLink = false, bool NoPage = false, string? Access = null);

public sealed record AppInput(string App);

/// <summary>The tap on "Grant": the app and, when the tap stands for one right only (the Google page), that right.</summary>
public sealed record GrantInput(string App, string? Only = null);

/// <summary>What the settings page of the store sends: the address of the docker app and, when apps reach JulOS under another address from inside their network, that one.</summary>
public sealed record StoreSettingsInput(string? DockerOrigin, string? HubInner);

/// <summary>Who a new app reaches when nobody answers (decision 150).</summary>
public sealed record DefaultAccessInput(string Access);

/// <summary>The docker app asks for an install code (<c>POST /api/store/v1/link-code</c>): the connected app that passed the check of the door and what the body said (null for a missing or wrong field; the service checks them).</summary>
public sealed record DoorCodeAsk(Guid KeyId, string? App, string? Origin, string? Label);

/// <summary>The code, once, with what the docker app hands the app (<see cref="Hub"/> the address of the centre, <see cref="Inner"/> the inner address when the setting names one) and the strong rights it did NOT carry (<see cref="Pending"/>: the owner's tap grants them in the store).</summary>
public sealed record DoorCodeDone(string Hub, string Code, string? Inner, IReadOnlyList<string> Pending);

/// <summary>The docker app asks whether an origin is linked (<c>GET /api/store/v1/link-state</c>).</summary>
public sealed record LinkStateAsk(Guid KeyId, string? Origin);

/// <summary>Whether the origin is linked now: its app id and the rights its key holds when it is.</summary>
public sealed record LinkStateDone(bool Linked, string? App, IReadOnlyList<string> Scopes);

/// <summary>The input of the image route: the app, and which image of it (<see cref="StoreRules.IconKind"/> or <see cref="StoreRules.ShotKind"/> with the number).</summary>
public sealed record MediaInput(string App, int? Shot);

/// <summary>What the route gives: the image (checked) and the ETag JulOS serves it with.</summary>
public sealed record MediaView(byte[] Bytes, string ContentType, string ETag);
