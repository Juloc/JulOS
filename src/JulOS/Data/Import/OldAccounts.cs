namespace JulOS.Import;

/// <summary>A person of the old JulOS, as its table <c>users</c> holds them. The authenticator secret is still as stored (<c>enc1:</c> and Base64 of the old key's AES-GCM, or plain text of a JulOS that had no key).</summary>
public sealed record OldPerson(Guid Id, string Name, string PasswordHash, string TotpStored, bool TotpConfirmed, long TotpLastStep, DateTimeOffset CreatedAt, Guid OidcSub);

/// <summary>One recovery code of the old JulOS: only the SHA-256 value, as there (the same value the base checks, RecoveryCodes.Hash).</summary>
public sealed record OldRecoveryCode(Guid UserId, string CodeHash);

/// <summary>One passkey of the old JulOS with every column the base's table has too (018_passkeys.sql of the base).</summary>
public sealed record OldPasskey(Guid Id, Guid UserId, byte[] CredentialId, byte[] PublicKey, long SignCount, string Name, Guid? Aaguid, bool BackupEligible, bool BackedUp, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt);

/// <summary>One line of the old security history (<c>security_audit</c>): who (by name), what, when.</summary>
public sealed record OldHistoryLine(long Id, DateTimeOffset At, string UserName, string Event, string? Detail);

/// <summary>A registered app of the old sign-in centre (<c>oidc_apps</c>), every column as stored: only the hash of the secret, never the secret.</summary>
public sealed record OldIssuerApp(Guid Id, string Name, string ClientId, string SecretHash, string[] RedirectUris, string[] PostLogoutUris, string? BackchannelUri, string[] Roles, bool Enabled,
    DateTimeOffset CreatedAt, DateTimeOffset SecretChangedAt, bool BackchannelPrivate);

/// <summary>A role of a person in an app of the old sign-in centre (<c>oidc_roles</c>).</summary>
public sealed record OldIssuerRole(Guid AppId, Guid UserId, string Role);

/// <summary>A signing key of the old sign-in centre (<c>oidc_keys</c>): the public part, and for the active key the private part sealed with the OLD key (the id of the row is the associated data).</summary>
public sealed record OldIssuerKey(Guid Id, string Kid, string Alg, byte[] PublicKey, byte[]? PrivateSealed, DateTimeOffset CreatedAt, DateTimeOffset? RetiredAt);

/// <summary>
/// What the sign-in centre of the old JulOS holds that the apps depend on (docs/ON-BASE.md step 3b): the apps (client id and the hash of the secret), the roles, the signing keys, and the address of the centre (the instance setting <c>oidc.issuer</c>, null when the old
/// server had it from the environment or not at all). Codes, access tokens, grants and the logout queue are flow state and are not read.
/// </summary>
public sealed record OldIssuer(IReadOnlyList<OldIssuerApp> Apps, IReadOnlyList<OldIssuerRole> Roles, IReadOnlyList<OldIssuerKey> Keys, string? IssuerAddress)
{
    /// <summary>A sign-in centre that was never used: no app, no role, no key, no address.</summary>
    public static OldIssuer Empty { get; } = new([], [], [], null);
}

/// <summary>An app link of the old JulOS (<c>app_links</c> with the rights of its <c>ai_apps</c> key): the sign-in client it made, the entry at the AI app, the generation, the rights. <see cref="RevokedAt"/> set: the link ended and is not carried.</summary>
public sealed record OldLink(Guid Id, string Origin, string Name, Guid? OidcAppId, string ReturnUri, DateTimeOffset LinkedAt, DateTimeOffset? RevokedAt, long Generation, Guid? AiRemoteId, string[] Scopes);

/// <summary>The app links of the old JulOS (step 4, S5): the links, the keys of apps that have no link (<c>ai_apps</c> nothing points at: made by hand, their key cannot be carried) and the rows of <c>app_notify_choice</c> (who has the notices of an app come from JulOS or from the app: left for step 5).</summary>
public sealed record OldLinks(IReadOnlyList<OldLink> Links, int UnlinkedKeys, int NotifyChoices)
{
    /// <summary>A copy from before the links (migration 035): nothing to carry.</summary>
    public static OldLinks Empty { get; } = new([], 0, 0);
}

/// <summary>A machine of the old JulOS (<c>hosts</c>): the person it belongs to, its name and when it was made. The old order (<c>sort</c>) is not carried: the list is ordered by the time it was made.</summary>
public sealed record OldHost(Guid Id, Guid UserId, string Name, DateTimeOffset CreatedAt);

/// <summary>An agent of the old JulOS (<c>agents</c>) with the HASH of its token as stored (the token itself was never kept): the same hash in the new JulOS lets an installed agent connect unchanged. Host name and system are what it reported.</summary>
public sealed record OldAgent(Guid HostId, Guid UserId, string TokenHash, DateTimeOffset CreatedAt, DateTimeOffset? LastSeen, string? Version, string? Platform, string? Hostname, string? Os, bool AutoUpdate, string Control);

/// <summary>
/// The machines of the old JulOS (step 6a): the hosts and their agents, and what is only counted for the notes: open enrolment codes (ten minutes, not carried) and saved connections (they stay in the backup, the apps that take over import them into the vault).
/// A copy from before the hosts (migration 008) has none.
/// </summary>
public sealed record OldHosts(IReadOnlyList<OldHost> Hosts, IReadOnlyList<OldAgent> Agents, int OpenCodes, int Connections)
{
    public static OldHosts Empty { get; } = new([], [], 0, 0);
}

/// <summary>A machine as the new JulOS will hold it: with the host name and system its agent reported.</summary>
public sealed record PlannedHost(Guid Id, Guid UserId, string Name, string? Hostname, string? Os, DateTimeOffset CreatedAt);

/// <summary>The machines part of the plan: the hosts and agents of the people who are carried (the agents with their hashes), and what was left out.</summary>
public sealed record HostPlan(IReadOnlyList<PlannedHost> Hosts, IReadOnlyList<OldAgent> Agents, int SkippedHosts, int SkippedAgents, int OpenCodes, int Connections);

/// <summary>An old link as the new JulOS will hold it: the connected app (with no key) and its link row, the rights cut to what the new JulOS offers and the ones that were dropped.</summary>
public sealed record PlannedLink(Guid Id, string Origin, string Name, Guid? OidcAppId, string ReturnUri, string[] Scopes, string[] DroppedScopes, DateTimeOffset LinkedAt, long Generation, Guid? AiRemoteId);

/// <summary>The links part of the plan: the live links, how many ended ones were left out, and what is only counted for the notes.</summary>
public sealed record LinkPlan(IReadOnlyList<PlannedLink> Links, int SkippedRevoked, int UnlinkedKeys, int NotifyChoices);

/// <summary>Everything the accounts part of the import reads from the restored copy of an old JulOS, from one snapshot. <see cref="PinnedOwner"/> is the instance setting <c>oidc.owner</c> (null: never pinned).</summary>
public sealed record OldAccounts(
    IReadOnlyList<OldPerson> People,
    IReadOnlyList<OldRecoveryCode> RecoveryCodes,
    IReadOnlyList<OldPasskey> Passkeys,
    IReadOnlyList<OldHistoryLine> History,
    Guid? PinnedOwner,
    OldIssuer Issuer,
    OldLinks? Links = null,
    OldHosts? Hosts = null,
    OldSettings? Settings = null);

/// <summary>The roles of the new JulOS the import gives (docs/ON-BASE.md, step 3): the pinned owner is the administrator, everybody else a member.</summary>
public static class ImportRoles
{
    public const string Owner = "admin";
    public const string Other = "member";
}

/// <summary>A person as the new JulOS will hold them: the id and the sub of the old one, the password hash as it is, the authenticator secret sealed with the NEW key, the role.</summary>
public sealed record PlannedPerson(Guid Id, string Name, string PasswordHash, byte[] TotpSealed, long TotpLastStep, DateTimeOffset CreatedAt, Guid Sub, string Role);

/// <summary>One history line of the new base (<c>account_audit</c>): the person it belongs to is found by name and time as the base's own migration does (decision 382), null when nobody fits.</summary>
public sealed record PlannedHistoryLine(DateTimeOffset At, string UserName, string Event, string? Detail, Guid? UserId);

/// <summary>A signing key as the new JulOS will hold it: the same row id and kid, the private part opened with the old key and sealed again with the NEW one (the row's id is the associated data in both).</summary>
public sealed record PlannedIssuerKey(Guid Id, string Kid, string Alg, byte[] PublicKey, byte[]? PrivateSealed, DateTimeOffset CreatedAt, DateTimeOffset? RetiredAt, string? PrivatePkcs8);

/// <summary>The sign-in centre part of the plan: the apps as they are, the roles of the people who are carried, the keys, and the address of the centre when the old server had it as a setting.</summary>
public sealed record IssuerPlan(IReadOnlyList<OldIssuerApp> Apps, IReadOnlyList<OldIssuerRole> Roles, int SkippedRoles, IReadOnlyList<PlannedIssuerKey> Keys, string? IssuerAddress);

/// <summary>What the import will write, made from <see cref="OldAccounts"/> by the pure rules of <c>AccountPlan</c>; nothing is written before the whole plan exists.</summary>
public sealed record AccountPlan(
    IReadOnlyList<PlannedPerson> People,
    IReadOnlyList<OldPerson> SkippedPeople,
    IReadOnlyList<OldRecoveryCode> RecoveryCodes,
    int SkippedRecoveryCodes,
    IReadOnlyList<OldPasskey> Passkeys,
    int SkippedPasskeys,
    IReadOnlyList<PlannedHistoryLine> History,
    string OwnerHow,
    IssuerPlan Issuer,
    LinkPlan? Links = null,
    HostPlan? Hosts = null,
    SettingsPlan? Settings = null);

/// <summary>A line of the report: a table, what the old JulOS had, what was carried and what was left out on purpose.</summary>
public sealed record ImportCount(string Table, long Old, long New, long Skipped)
{
    public bool Matches => Old == New + Skipped;
}

/// <summary>The report of an import: the counts per table, the history events and the notes about what did not fit.</summary>
public sealed record ImportReport(IReadOnlyList<ImportCount> Counts, IReadOnlyList<string> HistoryEvents, IReadOnlyList<string> Notes);

/// <summary>The import stops with this and writes nothing: a wrong key, a staging copy that is in use, a target that is not empty. The text is for the person at the console and never holds a secret.</summary>
public sealed class ImportException(string message) : Exception(message);

/// <summary>A saved connection of the old JulOS (<c>connections</c>), every column the Remote app's entry needs, as stored: the password is still sealed with the old key (the id of the connection is the associated data).</summary>
public sealed record OldConnection(Guid Id, Guid UserId, string Name, string Kind, string Host, int Port, string Username, byte[]? Secret, Guid? HostId, string? HostKey, string? CertFingerprint, bool DriveShare, bool DriveWrite,
    string Domain, string Notes, string KeyboardLayout, string Program, string WorkDir, bool KeepAlive, string CustomCommand, bool OwnLogin, string Resolution, bool Performance);

/// <summary>The login of an old host (<c>hosts.login_*</c>): the user, the password sealed with the old key (the id of the HOST is the associated data) and the addresses the password may be sent to.</summary>
public sealed record OldHostLogin(Guid HostId, Guid UserId, string? User, byte[]? Secret, string[] Targets);

/// <summary>What the import of the connections reads: the rows and the logins of the hosts they may use.</summary>
public sealed record OldConnections(IReadOnlyList<OldConnection> Connections, IReadOnlyList<OldHostLogin> HostLogins);
