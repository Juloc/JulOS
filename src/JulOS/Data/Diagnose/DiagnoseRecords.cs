using JulOS.Errors;

namespace JulOS.Diagnose;

/// <summary>How one line of the diagnose page stands: fine, needs a look, broken, or only information (not counted).</summary>
public enum Health { Ok, Warn, Fail, Info }

/// <summary>
/// How a link of a connected app stands on the page: <see cref="Live"/> (its key lives and the app answered, or was not asked yet), <see cref="Silent"/> (its key lives but the app did not answer its last read),
/// <see cref="Cut"/> (taken back, and no live link of the same app took its place) or <see cref="Replaced"/> (a newer link of the same app is live: a leftover, information only).
/// </summary>
public enum LinkState { Live, Silent, Cut, Replaced }

/// <summary>The three groups of the errors of the apps the page shows (<see cref="DiagnoseRules.StateOf"/>).</summary>
public enum ErrorState { New, Rare, Fixed }

/// <summary>A link of a connected app as the page shows it: <see cref="StoreApp"/> is the id the store knows the app by (null when the link names none, then there is no "Connect again").</summary>
public sealed record DiagConnection(Guid Id, string Name, string Origin, string? StoreApp, DateTimeOffset LinkedAt, DateTimeOffset? RevokedAt);

/// <summary>The backup as the page shows it: whether the daily run is on, when the next one is due (null while it is off) and what the runs said last.</summary>
public sealed record DiagBackup(bool Enabled, DateTimeOffset? Next, Backup.BackupStatusRow Status);

/// <summary>One group of errors with the app it came from.</summary>
public sealed record DiagErrorGroup(Guid AppId, string AppName, ErrorGroup Group);

/// <summary>Everything the page itself shows without an outside call (one trip): the moment of the reading, the links, the backup and the newest error groups of all apps (<see cref="DiagnoseRules.MaxGroups"/> at most; <see cref="ErrorsTotal"/> counts all).</summary>
/// <see cref="Silent"/> holds the origins of live links whose app did not answer the last read of its about (kept in memory by the desktop's worker, no outside call here); <see cref="KeyOpen"/> says the recovery key of the backup is not confirmed yet.
public sealed record DiagnoseView(DateTimeOffset Now, IReadOnlyList<DiagConnection> Connections, DiagBackup Backup, IReadOnlyList<DiagErrorGroup> Errors, int ErrorsTotal)
{
    public IReadOnlySet<string> Silent { get; init; } = new HashSet<string>();

    public bool KeyOpen { get; init; }

    /// <summary>Whether JulOS holds the key of Caddy's setup door (the start package made it); without it the domain and the certificates are not read here, and the page says where they are.</summary>
    public bool CaddySetup { get; init; }

    /// <summary>The address of Caddy's own pages, when a live link names it.</summary>
    public string? CaddyOrigin { get; init; }
}

/// <summary>The running version of an app (its <c>/api/about</c>) against the one of the store's catalog; both null when not known.</summary>
public sealed record DiagVersion(string Name, string? Running, string? Base, string? Catalog, bool Reached);

/// <summary>The versions part: JulOS itself and the linked apps that the store knows.</summary>
public sealed record DiagVersions(string JulOS, string JulOSBase, IReadOnlyList<DiagVersion> Apps, bool CatalogReached);

/// <summary>One group of the detail page.</summary>
public sealed record DiagErrorDetail(Guid AppId, string AppName, ErrorGroup Group, DateTimeOffset Now);
