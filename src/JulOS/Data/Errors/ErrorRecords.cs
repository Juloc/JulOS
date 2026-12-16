using System.Text.Json;

namespace JulOS.Errors;

/// <summary>One report as the door accepts it, after <see cref="ErrorRules.Read"/> checked every field: the app's own group (<see cref="Fingerprint"/>, 16 lowercase hex), what failed, where, and how often it happened since the app's last call.</summary>
public sealed record ErrorReport(string Kind, string Type, string Fingerprint, IReadOnlyList<string> Frames, string? Path, int? Status, string? Source, string AppVersion, string BaseVersion, DateTimeOffset FirstTime, DateTimeOffset Time, long Count);

/// <summary>The reports of one call as the door read them (the body is a JSON object with a list <c>reports</c>); <c>KeyId</c> is the id of the connect key that passed the check, the only thing known of the caller.</summary>
public sealed record ErrorsTake(Guid KeyId, IReadOnlyList<JsonElement> Reports);

/// <summary>What the door answers with 202: how many reports were kept and how many were dropped (a bad one, or one past the 50th).</summary>
public sealed record ErrorsTaken(int Taken, int Dropped);

/// <summary>One group of an app as the owner reads it.</summary>
public sealed record ErrorGroup(string Fingerprint, string Kind, string Type, string? Path, int? Status, string? Source, IReadOnlyList<string> Frames, string AppVersion, string BaseVersion, DateTimeOffset FirstSeen, DateTimeOffset LastSeen, long Count);

/// <summary>The question of the list: an app (the id of its link) and the page (from 1).</summary>
public sealed record AppErrorsAsk(Guid AppId, int Page = 1);

/// <summary>A page of the groups of one app, newest <c>last_seen</c> first, with how many groups there are in all.</summary>
public sealed record AppErrorsView(Guid AppId, string AppName, IReadOnlyList<ErrorGroup> Groups, int Total, int Page, int PageSize);

/// <summary>What to clear: one group (<c>Fingerprint</c>) or, with none, all of the app's.</summary>
public sealed record AppErrorsClear(Guid AppId, string? Fingerprint);
