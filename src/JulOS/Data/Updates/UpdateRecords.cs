namespace JulOS.Updates;

/// <summary>
/// One waiting update as the list keeps it (table <c>update_items</c>, docs/UPDATES-DOOR.md). <see cref="Kind"/> is <c>app</c> (a store app), <c>agent</c> (the agents of one machine) or <c>julos</c>; <see cref="State"/> is <c>ready</c>, <c>running</c>, <c>done</c>, <c>put_back</c> or <c>failed</c>.
/// <see cref="UserId"/> is the owner of the machine of an agent (null for the others); <see cref="System"/> a system app, which the docker app does not update by a button (the start answers <c>not_yet</c>).
/// </summary>
public sealed record UpdateItem(string Id, string Kind, Guid? MachineId, string Machine, string? App, string Name, string? From, string To, bool Security, bool Restart, long? Size, bool System, string State, Guid? JobId, Guid? UserId, string? AnswerUrl = null);

/// <summary>A line of a step: a stable key, the English text and its state (<c>wait</c>, <c>running</c>, <c>done</c>, <c>failed</c>).</summary>
public sealed record UpdateLine(string Key, string Text, string State);

/// <summary>One of the five fixed steps (<see cref="UpdateSteps.Keys"/>). <see cref="Done"/>, <see cref="Total"/> and <see cref="Unit"/> only where the source says a count; the times are those the worker saw.</summary>
public sealed record UpdateStep(string Key, string State, IReadOnlyList<UpdateLine> Lines, int? Done = null, int? Total = null, string? Unit = null, DateTimeOffset? StartedAt = null, DateTimeOffset? EndedAt = null);

/// <summary>A run of an update. <see cref="Remote"/> is the job at the docker app (null for an agent). <see cref="State"/> is <c>running</c>, <c>done</c>, <c>put_back</c> or <c>failed</c>; <see cref="Outcome"/> the fixed code it ended with.</summary>
public sealed record UpdateJob(Guid Id, string ItemId, string Kind, string? Remote, Guid? HostId, Guid? UserId, string Name, string To, string? From, Guid StartedBy, string State, IReadOnlyList<UpdateStep> Steps, string? Outcome, DateTimeOffset StartedAt, DateTimeOffset? EndedAt, bool Noticed, IReadOnlyList<string>? Roles = null, string? PageUrl = null, bool Asks = false)
{
    /// <summary>Whether the order has gone out: the docker app named its job, or the agent roles that must come back are written. A job is kept BEFORE the order is sent.</summary>
    public bool Sent => Kind == UpdateRules.Agent ? Roles is { Count: > 0 } : Remote is not null;
}

/// <summary>The list as the door gives it: the items the person may see and when the worker last checked.</summary>
public sealed record UpdateList(IReadOnlyList<UpdateItem> Items, DateTimeOffset? CheckedAt);

/// <summary>The asks of the door: the person's sub as sent, the connected app whose key called, and the item or job named.</summary>
public sealed record UpdateAsk(string? Sub, Guid AppId, string? Id = null);


/// <summary>What the worker found out outside the database: the catalog of the docker app (null when it could not be asked: the app rows stay as they were), and the shipped agent file (null: none).</summary>
public sealed record UpdateSnapshot(IReadOnlyList<JulOS.Store.DockerApp>? Apps, JulOS.Hosts.AgentFile? Agent);

/// <summary>An agent of one machine as the list is made from it: the host and its owner, the name, and the version of the agent that answers.</summary>
public sealed record AgentCandidate(Guid HostId, Guid UserId, string Name, string? Version);

/// <summary>A notice to send (or, when the person's account is gone, only to mark): the person, their language, the kind (<c>available</c>, <c>done</c>, <c>put_back</c>) and what it names. <see cref="Key"/> marks it once sent (the item and version for <c>available</c>, the job for the others).</summary>
public sealed record UpdateNotice(Guid Person, string? Lang, string Kind, string Name, string? From, string To, string ItemId, Guid? JobId, bool Gone = false);




/// <summary>A stored update notice of a person, as the tidying reads it.</summary>
public sealed record NoticeRow(long Id, Guid Person, string Kind, string? Key);

/// <summary>A start that is written but not sent: the job and the item as it was before (put back when the order is refused).</summary>
public sealed record UpdateReservation(UpdateJob Job, UpdateItem Item, string Who, string AppOrigin, bool Finished = false);

/// <summary>What the sending of an order came to. With a refusal nothing runs; else the docker app's job or the roles that must come back, and the first steps.</summary>
public sealed record UpdateSent(JulOS.Tools.DoorRefusal? Refusal, string? Remote, IReadOnlyList<string> Roles, IReadOnlyList<UpdateStep> Steps);

/// <summary>The reservation and what came of it, for the write that keeps or undoes it.</summary>
public sealed record UpdateSettle(UpdateReservation Reservation, UpdateSent Sent);
