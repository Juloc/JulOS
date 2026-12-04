using JulOS.Backend.Data;
using JulOS.Backend.Logic;
using JulOS.Backend.Services;

namespace JulOS.Frontend.Mcp;

/// <summary>
/// Tells the person that an agent waits for an approval (docs/TOOL-STATEMENTS.md, owner's decision 3): the push goes only to the bound person, holds only names and codes (<see cref="PushPayload.BuildAsk"/>), at most 10 an hour. During the person's
/// quiet hours (Settings, Push messages, Quiet time) nothing is sent: the request is marked <c>held</c> and the minute worker (<see cref="ToolProposalWorker"/>) pushes it when the quiet hours end, as one push for all that wait then.
/// What became of the push is stored in <c>tool_proposals.notified</c>: push, held, none (no device), dropped (limit or failure).
/// </summary>
internal sealed class ToolAskNotifier(PushStore pushStore, PushService push, ToolProposalStore proposals, HitCounter hits, TimeProvider time)
{
    public const int PerPersonPerHour = 10;

    /// <summary>A new request: sends now, or holds it for the quiet hours. Returns the word stored in <c>notified</c>.</summary>
    public async Task<string> NotifyNewAsync(ToolProposal p, CancellationToken ct)
    {
        string result;
        if (AlertRules.InQuietHours(await pushStore.SettingsAsync(p.UserId, ct), time.GetUtcNow())) result = "held";
        else result = await SendAsync(p.UserId, p, 1, ct);
        await proposals.SetNotifiedAsync(p.Id, result, ct);
        return result;
    }

    /// <summary>The worker's turn: pushes the held requests of every person whose quiet hours have ended (one push for each person, naming the newest and how many wait). Returns how many people were pushed.</summary>
    public async Task<int> SendHeldAsync(CancellationToken ct)
    {
        var pushed = 0;
        foreach (var person in (await proposals.HeldAsync(ct)).GroupBy(p => p.UserId))
        {
            if (AlertRules.InQuietHours(await pushStore.SettingsAsync(person.Key, ct), time.GetUtcNow())) continue;
            var rows = person.OrderBy(p => p.CreatedAt).ToList();
            var result = await SendAsync(person.Key, rows[^1], rows.Count, ct);
            foreach (var row in rows) await proposals.SetNotifiedAsync(row.Id, result, ct);
            pushed++;
        }
        return pushed;
    }

    private async Task<string> SendAsync(Guid userId, ToolProposal p, int count, CancellationToken ct)
    {
        if (!hits.Allow("ask-push:" + userId, PerPersonPerHour, TimeSpan.FromHours(1))) return "dropped";
        var outcome = await push.SendAsync(userId, PushPayload.BuildAsk(p.AppName, p.ClientName, p.Tool, p.Id, count), ct);
        return outcome.Sent > 0 ? "push" : outcome.Devices == 0 ? "none" : "dropped";
    }
}

/// <summary>The minute timer for approvals: approved requests not used in 5 minutes expire, used ones without an end fail, finished ones lose their values, held pushes go out when the quiet hours end.</summary>
internal sealed class ToolProposalWorker(ToolProposalStore proposals, ToolAskNotifier notifier, ILogger<ToolProposalWorker> log) : BackgroundService
{
    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        using var timer = new PeriodicTimer(TimeSpan.FromMinutes(1));
        do
        {
            try { await TickAsync(stoppingToken); }
            catch (OperationCanceledException) { return; }
            catch (Exception e) { log.LogWarning("Approvals of agents: the minute tick failed ({Type})", e.GetType().Name); }
        }
        while (await timer.WaitForNextTickAsync(stoppingToken).ConfigureAwait(false));
    }

    internal async Task TickAsync(CancellationToken ct)
    {
        await proposals.TickAsync(ct);
        await notifier.SendHeldAsync(ct);
    }
}
