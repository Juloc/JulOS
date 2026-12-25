namespace JulOS.Ai;

/// <summary>What an app answered about the AI switches of a person, or why there is nothing to show yet.</summary>
public enum AiSight
{
    /// <summary>Not asked yet: the row is there, its switches are not.</summary>
    Waiting,
    Ok,
    /// <summary>The app has no such door yet (404 without the code <c>hub.no_person</c>).</summary>
    Old,
    /// <summary>The app has no account of this person (404 <c>hub.no_person</c>).</summary>
    NeverOpened,
    /// <summary>No answer in time, or one that is no answer.</summary>
    Silent,
}

/// <summary>The door's answer <c>{ai, linked, enabled, tools}</c> (base CONTRACT.md); <see cref="Tools"/> null: the app has no tool that changes data.</summary>
public sealed record AiAnswer(AiSight Sight, bool Ai = false, bool Linked = false, bool Enabled = false, bool? Tools = null)
{
    public static readonly AiAnswer Waiting = new(AiSight.Waiting), Old = new(AiSight.Old), Never = new(AiSight.NeverOpened), Silent = new(AiSight.Silent);
}

/// <summary>One linked app of the caller: what the desk shows of it, and what the order needs. <see cref="Single"/>: "Alle einschalten" leaves it alone.</summary>
public sealed record AiApp(Guid Id, string Name, string Picture, string Origin, string ClientId, string Alg, bool AllowPrivate, bool Single);

/// <summary>One press: the app and the values to set (both null: only ask).</summary>
public sealed record AiPress(Guid App, bool? Enabled = null, bool? Tools = null);

/// <summary>The linked apps of one person, in the order the page shows them; <see cref="HasAi"/>: an AI app is connected to JulOS, so an app without a link to the AI can be given one.</summary>
public sealed record AiApps(IReadOnlyList<AiApp> Items, bool HasAi = true);

public sealed record AiPresses(IReadOnlyList<AiPress> Items);

public sealed record AiReplies(IReadOnlyList<AiReply> Items);

/// <summary>The app's answer to one order; <see cref="Failed"/>: a set that was not confirmed.</summary>
public sealed record AiReply(Guid App, AiAnswer Answer, bool Failed = false);

public static class AiPaths
{
    /// <summary>The door of a linked app for a person's AI switches (base decision 1064).</summary>
    public const string AppChoicePath = "/api/auth/hub/ai-choice";

    /// <summary>The page of a linked app that asks JulOS for the AI for it (base decision 1059).</summary>
    public const string AppAllowPath = "/settings/outside/ai/allow";

    public const int AnswerCap = 4096;

    /// <summary>The catalog id of the one app "Alle einschalten" never takes (it holds money).</summary>
    public const string SingleAppId = "finance";
}
