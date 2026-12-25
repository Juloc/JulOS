using Base.Accounts;
using Base.Core;
using Base.Service;
using JulOS.Hosts;
using JulOS.Links;

namespace JulOS.Ai;

/// <summary>The linked apps of the CALLER, without asking any of them: the rows the page writes at once.</summary>
[NoTool("about a person's AI switches: a person's own step on a page, never an AI's (TOOL-04)")]
public sealed class ReadAiApps(AiSwitches switches, IAiEntries ai) : Service<None, AiApps>
{
    public override ServiceInfo Info => new(Op.Read, Permissions.Session);

    protected override async ValueTask<Result<AiApps>> Run(Call<None> c) => new AiApps(await switches.AppsAsync(c.Caller, c.Ct), await ai.BaseAsync(c.Ct) is not null);
}

/// <summary>
/// Asks or sets the two AI switches of the CALLER in their linked apps (base decision 1064). The person is the caller and nobody else; an app that is not in their list is not asked. Only a person's browser session may use it: the order it
/// signs turns things on. An Execute service: it calls other servers, side by side, inside no transaction. Each app's set is one history line.
/// </summary>
[NoTool("gives an app's AI its rights: only the person's own press, never an AI's (TOOL-04)")]
public sealed class SendAiOrders(AiSwitches switches, AuditStore audit, Hits hits) : Service<AiPresses, AiReplies>
{
    public const string Event = "ai.choice.set";

    /// <summary>The presses one person may make in a minute (asking and setting each their own count).</summary>
    public const int AsksPerMinute = 30, SetsPerMinute = 30;

    public const int MaxOrders = 100;

    public override ServiceInfo Info => new(Op.Execute, Permissions.Session);

    protected override async ValueTask<Result<AiReplies>> Run(Call<AiPresses> c)
    {
        if (c.Caller.Via != Via.Browser) return Error.Forbidden();
        var orders = c.In.Items;
        if (orders.Count > MaxOrders) return Error.TooMany(60);
        var sets = orders.Any(o => o.Enabled is not null || o.Tools is not null);
        if (!hits.Allow((sets ? "ai-set:" : "ai-ask:") + c.UserId.ToString("N"), sets ? SetsPerMinute : AsksPerMinute, TimeSpan.FromMinutes(1))) return Error.TooMany(60);
        var apps = (await switches.AppsAsync(c.Caller, c.Ct)).ToDictionary(a => a.Id);
        var mine = orders.Where(o => apps.ContainsKey(o.App)).DistinctBy(o => o.App).Select(o => (apps[o.App], o)).ToList();
        var replies = await switches.SendAsync(c.UserId, mine, c.Ct);
        foreach (var ((app, order), reply) in mine.Zip(replies))
        {
            if (order.Enabled is null && order.Tools is null) continue;
            var said = new List<string>();
            if (order.Enabled is { } on) said.Add($"KI in {app.Name}: {(on ? "an" : "aus")}");
            if (order.Tools is { } may) said.Add($"KI darf in {app.Name} etwas tun: {(may ? "an" : "aus")}");
            await audit.AddAsync(c.Caller.Name, Event, c.Client.Address, string.Join(", ", said) + (reply.Failed ? " (nicht bestätigt)" : ""), CancellationToken.None);
        }
        return new AiReplies(replies);
    }
}
