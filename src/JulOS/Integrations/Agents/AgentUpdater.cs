using System.Collections.Concurrent;
using System.Text.Json;

namespace JulOS.Hosts;

/// <summary>What an update came to: the status, the new version on success, else a code for the person (<c>host.update.*</c>, I18N-02).</summary>
public sealed record UpdateOutcome(int Status, string? Version, string? Code)
{
    public bool Ok => Status == 200;
}

/// <summary>
/// Orders a connected agent to update itself (moved from the old JulOS): only the fixed path of the file this server ships and its SHA-256, never an address from a request. Used by the button of the host page and by the automatic update at connect (a switch at the agent, off
/// by default). The agent fetches the file itself, checks the sum and the release signature and replaces itself; the answer comes before it restarts.
/// </summary>
public sealed class AgentUpdater(AgentRelease release, ILogger<AgentUpdater> log, TimeProvider time)
{
    /// <summary>Against loops: when an automatic update failed or did not bring the agent to the version, it tries again for that host only after this time.</summary>
    public static readonly TimeSpan AutoCooldown = TimeSpan.FromMinutes(10);

    private readonly ConcurrentDictionary<(Guid Host, string Role), DateTimeOffset> _lastAuto = new();

    /// <summary>The words an agent (0.16.0 and later) says why it did not install what it fetched. Only these reach a person; anything else it sends is <c>refused</c>.</summary>
    private static readonly string[] Reasons = ["unsigned", "bad_signature", "no_ssh_keygen", "verify_failed"];

    public async Task<UpdateOutcome> UpdateAsync(AgentLink link, CancellationToken ct)
    {
        if (release.Latest() is not { } latest) return new UpdateOutcome(503, null, "no_file");
        if (!AgentLinks.CanUpdate(link.Version)) return new UpdateOutcome(409, null, "too_old");
        if (!AgentLinks.IsNewer(latest.Version, link.Version)) return new UpdateOutcome(409, null, "current");
        AgentReply reply;
        try { reply = await link.UpdateAsync(AgentRelease.Path, latest.Sha256, latest.Version, ct).ConfigureAwait(false); }
        catch (AgentUnavailableException) { return new UpdateOutcome(502, null, "unreachable"); }
        if (reply.Status == 200)
        {
            log.LogInformation("Agent update {Host}: {From} to {To} ordered, the agent restarts", link.HostId, link.Version ?? "?", latest.Version);
            return new UpdateOutcome(200, latest.Version, null);
        }
        var reason = Reason(reply.Json);
        log.LogWarning("Agent update {Host}: refused by the agent ({Status}, {Reason})", link.HostId, reply.Status, reason);
        return new UpdateOutcome(reply.Status == 409 ? 409 : 502, null, reason);
    }

    private static string Reason(string json)
    {
        try
        {
            using var doc = JsonDocument.Parse(json);
            return doc.RootElement.ValueKind == JsonValueKind.Object && doc.RootElement.TryGetProperty("code", out var code) && code.ValueKind == JsonValueKind.String
                && Reasons.FirstOrDefault(code.ValueEquals) is { } known ? known : "refused";
        }
        catch (JsonException) { return "refused"; }
    }

    /// <summary>At connect: when the switch is on and the agent is behind, it is updated (at most every <see cref="AutoCooldown"/> per host).</summary>
    public async Task OnConnectedAsync(AgentLink link, bool autoUpdate)
    {
        if (autoUpdate) await TryAutoAsync(link).ConfigureAwait(false);
    }

    /// <summary>The same without asking for the switch (it was just set).</summary>
    public async Task TryAutoAsync(AgentLink link)
    {
        if (release.Latest() is not { } latest || !AgentLinks.CanUpdate(link.Version) || !AgentLinks.IsNewer(latest.Version, link.Version)) return;
        var now = time.GetUtcNow();
        var key = (link.HostId, link.Role);
        if (_lastAuto.TryGetValue(key, out var last) && now - last < AutoCooldown) return;
        _lastAuto[key] = now;
        var outcome = await UpdateAsync(link, CancellationToken.None).ConfigureAwait(false);
        log.LogInformation("Agent update {Host} (automatic): {Result}", link.HostId, outcome.Ok ? "ordered" : outcome.Code);
    }
}
