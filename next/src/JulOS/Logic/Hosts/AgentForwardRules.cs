using System.Collections.Concurrent;

namespace JulOS.Hosts;

/// <summary>
/// The pure rules of the agent door for apps (decision 57, docs/AGENT-DOOR.md): JulOS checks only the SHAPE of a request it forwards, never its meaning. A new feature of an app therefore needs no update of JulOS; what an agent allows is the agent's own permission file.
/// </summary>
public static class AgentForwardRules
{
    public const int MaxPath = 512, MaxBody = 256 * 1024, MinTimeout = 1, MaxTimeout = 120, DefaultTimeout = 30, MaxInFlight = 8, PerMinute = 120;

    /// <summary>The request body of the door: the forwarded body at most, plus the envelope.</summary>
    public const long BodyCap = MaxBody + 2048;

    public static readonly string[] Methods = ["GET", "POST", "PUT", "DELETE"];

    public static bool MethodOk(string? method) => method is not null && Methods.Contains(method, StringComparer.Ordinal);

    /// <summary>A path of the agent API v1: starts with <c>/v1/</c>, printable ASCII without a blank, no <c>..</c>, <c>//</c> or <c>#</c>, and no <c>%</c> before the query (so an encoded <c>..</c> cannot reach the agent's path). A query (<c>?</c>) is part of the path and the agent's to read.</summary>
    public static bool PathOk(string? path) =>
        path is { Length: > 4 and <= MaxPath } && path.StartsWith("/v1/", StringComparison.Ordinal) && path.All(ch => ch is > ' ' and < (char)127 && ch != '#') && !path.Contains("..", StringComparison.Ordinal) && !path.Contains("//", StringComparison.Ordinal) && !path.Split('?', 2)[0].Contains('%');

    public static bool BodyOk(string? json) => json is null || System.Text.Encoding.UTF8.GetByteCount(json) <= MaxBody;

    /// <summary>The wait for the agent in seconds: the default when none is given, null when it is out of 1 to 120.</summary>
    public static TimeSpan? Timeout(int? seconds) => seconds is null ? TimeSpan.FromSeconds(DefaultTimeout) : seconds is >= MinTimeout and <= MaxTimeout ? TimeSpan.FromSeconds(seconds.Value) : null;
}

/// <summary>At most <see cref="AgentForwardRules.MaxInFlight"/> requests of apps in flight per machine: one that would be the ninth is refused at once, never queued.</summary>
public sealed class ForwardGates
{
    private readonly ConcurrentDictionary<Guid, SemaphoreSlim> _gates = new();

    /// <summary>A place for one more request, or null; dispose the result to give it back.</summary>
    public IDisposable? TryEnter(Guid host)
    {
        var gate = _gates.GetOrAdd(host, _ => new SemaphoreSlim(AgentForwardRules.MaxInFlight));
        return gate.Wait(0) ? new Place(gate) : null;
    }

    private sealed class Place(SemaphoreSlim gate) : IDisposable
    {
        private int _done;
        public void Dispose() { if (Interlocked.Exchange(ref _done, 1) == 0) gate.Release(); }
    }
}
