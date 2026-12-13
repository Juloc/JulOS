namespace JulOS.Hosts;

/// <summary>An agent's answer: the HTTP status and its JSON (passed on unchanged, but checked to be valid JSON).</summary>
public sealed record AgentReply(int Status, string Json);

/// <summary>The agent does not answer (not connected, too slow, an answer that is not valid or too large).</summary>
public sealed class AgentUnavailableException(string message, Exception? inner = null) : Exception(message, inner)
{
    /// <summary>Why it does not answer: set by the link for the two causes a caller tells apart (the agent door of the apps answers 504 and 502 for them).</summary>
    public AgentFailure Failure { get; init; }
}

public enum AgentFailure { Gone, Timeout, TooLarge }

/// <summary>The largest answer of an agent that is taken (the limit of the agent API v1): the JSON of its <c>body</c> as UTF-8 bytes, not characters. A whole message above <see cref="AgentLink.MaxTextBytes"/> ends the link instead.</summary>
public static class AgentLimits
{
    public const int MaxResponseBytes = 600_000;
}
