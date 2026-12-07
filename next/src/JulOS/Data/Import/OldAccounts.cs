namespace JulOS.Import;

/// <summary>A person of the old JulOS, as its table <c>users</c> holds them. The authenticator secret is still as stored (<c>enc1:</c> and Base64 of the old key's AES-GCM, or plain text of a JulOS that had no key).</summary>
public sealed record OldPerson(Guid Id, string Name, string PasswordHash, string TotpStored, bool TotpConfirmed, long TotpLastStep, DateTimeOffset CreatedAt, Guid OidcSub);

/// <summary>One recovery code of the old JulOS: only the SHA-256 value, as there (the same value the base checks, RecoveryCodes.Hash).</summary>
public sealed record OldRecoveryCode(Guid UserId, string CodeHash);

/// <summary>One passkey of the old JulOS with every column the base's table has too (018_passkeys.sql of the base).</summary>
public sealed record OldPasskey(Guid Id, Guid UserId, byte[] CredentialId, byte[] PublicKey, long SignCount, string Name, Guid? Aaguid, bool BackupEligible, bool BackedUp, DateTimeOffset CreatedAt, DateTimeOffset? LastUsedAt);

/// <summary>One line of the old security history (<c>security_audit</c>): who (by name), what, when.</summary>
public sealed record OldHistoryLine(long Id, DateTimeOffset At, string UserName, string Event, string? Detail);

/// <summary>Everything the accounts part of the import reads from the restored copy of an old JulOS, from one snapshot. <see cref="PinnedOwner"/> is the instance setting <c>oidc.owner</c> (null: never pinned).</summary>
public sealed record OldAccounts(
    IReadOnlyList<OldPerson> People,
    IReadOnlyList<OldRecoveryCode> RecoveryCodes,
    IReadOnlyList<OldPasskey> Passkeys,
    IReadOnlyList<OldHistoryLine> History,
    Guid? PinnedOwner);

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

/// <summary>What the import will write, made from <see cref="OldAccounts"/> by the pure rules of <c>AccountPlan</c>; nothing is written before the whole plan exists.</summary>
public sealed record AccountPlan(
    IReadOnlyList<PlannedPerson> People,
    IReadOnlyList<OldPerson> SkippedPeople,
    IReadOnlyList<OldRecoveryCode> RecoveryCodes,
    int SkippedRecoveryCodes,
    IReadOnlyList<OldPasskey> Passkeys,
    int SkippedPasskeys,
    IReadOnlyList<PlannedHistoryLine> History,
    string OwnerHow);

/// <summary>A line of the report: a table, what the old JulOS had, what was carried and what was left out on purpose.</summary>
public sealed record ImportCount(string Table, long Old, long New, long Skipped)
{
    public bool Matches => Old == New + Skipped;
}

/// <summary>The report of an import: the counts per table, the history events and the notes about what did not fit.</summary>
public sealed record ImportReport(IReadOnlyList<ImportCount> Counts, IReadOnlyList<string> HistoryEvents, IReadOnlyList<string> Notes);

/// <summary>The import stops with this and writes nothing: a wrong key, a staging copy that is in use, a target that is not empty. The text is for the person at the console and never holds a secret.</summary>
public sealed class ImportException(string message) : Exception(message);
