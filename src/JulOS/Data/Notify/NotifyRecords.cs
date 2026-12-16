using Base.Web;

namespace JulOS.Notify;

/// <summary>A message an app tells (<c>POST /api/apps/notify</c>) with the app that sent it (found by its key): the connected app's id, its name and its origin as JulOS holds them, never as the message says.</summary>
public sealed record NotifyAsk(Guid AppId, string AppName, string Origin, HubMessage Message);

/// <summary>A person a message is for: the id and the sub the app knows them by (<c>person_sub</c>, decision 8). A person who has not signed in through the centre yet has none (null): the internal id is never given to an app, so the answer names no person for them.</summary>
public sealed record NoticeRecipient(Guid UserId, string? Sub);

/// <summary>Who a message may reach: the link the app has (null: it is not linked or its link ended) and the people with a role in THAT app (a person named by the app who has none is not among them).</summary>
public sealed record NoticePlan(Guid? OidcAppId, IReadOnlyList<NoticeRecipient> Recipients);

/// <summary>What became of a message: dropped for a fixed reason (<c>duplicate</c>, <c>no_recipient</c>), refused for the app's limit, or delivered, with what each person got (<c>hub</c>: in the bell and as a push; <c>limit</c>; <c>failed</c>).</summary>
public sealed record NoticeOutcome(string? Dropped, bool AppLimit, IReadOnlyList<NoticeResult> Results);

/// <summary><c>Person</c> is the sub of the person; null (left out of the answer) for a person who has no sub yet.</summary>
public sealed record NoticeResult(string? Person, string Delivered);

// ---- foreign apps (decision 129) ----

/// <summary>What a foreign client's notify token stands for (found by the check of the door): the client's id, its name and its origin as JulOS holds them, never as a message says.</summary>
public sealed record ForeignClient(Guid Id, string Name, string Origin);

/// <summary>Who a message of a foreign app is for: <c>admins</c> (the first role), <c>everyone</c> (any role) or one <c>person</c> (the sub, a Guid; they must hold a role).</summary>
public sealed record ForeignAudienceAsk(Guid ClientId, string Audience, Guid? To);
