using System.Text;
using System.Text.Json;
using Base.Accounts;
using Base.Core;
using Base.Service;
using Base.Web;
using JulOS.Hosts;
using JulOS.Hub;
using JulOS.Links;
using JulOS.Tools;

namespace JulOS.Updates;

/// <summary>
/// The door for apps with the right <c>updates</c> (docs/UPDATES-DOOR.md): <c>GET /api/updates/v1</c> the list, <c>POST /api/updates/v1/start</c> an update, <c>GET /api/updates/v1/jobs/{jobId}</c> its steps. The doors only read the request and write the answer; the rules are the services
/// (<see cref="ReadUpdatesForApp"/>, <see cref="ReserveUpdateForApp"/> and <see cref="SettleUpdateForApp"/> around <see cref="UpdateSender"/>, <see cref="ReadUpdateJobForApp"/>). The key is not bound to a person: the app names one in <c>X-JulOS-Person</c> who holds a role in THAT app (decision 42), and what they see is decided by <see cref="UpdateRules"/>.
/// </summary>
internal static class UpdateDoors
{
    /// <summary>The probes of a key that did not pass (is it a live key at all?) one address may make in a minute.</summary>
    private const int ProbesPerMinute = 30;

    public static async ValueTask<bool> Check(HttpContext ctx)
    {
        var apps = ctx.RequestServices.GetRequiredService<ConnectedApps>();
        if (await apps.PassAsync(ctx, LinkRules.Updates)) return true;
        // a start with a live key that lacks the right goes into the history, once an hour; the answer stays the guard's refusal
        var hits = ctx.RequestServices.GetRequiredService<Hits>();
        if (ctx.Request.Path == UpdatePaths.Start && ConnectedApps.BearerOf(ctx.Request) is { } bearer && hits.Allow(ConnectedApps.LimitKey(ctx, "updates-probe"), ProbesPerMinute, TimeSpan.FromMinutes(1))
            && await apps.FindAsync(bearer, ctx.RequestAborted) is { } app && UpdateHistory.FirstThisHour(hits, app.Id, "no_right"))
            await ctx.RequestServices.GetRequiredService<AuditStore>().AddAsync(app.Name, UpdateHistory.Refused, ctx.RequestServices.GetRequiredService<IClientReader>().Read(ctx).Address, $"the key has no right updates, app={app.Origin}", ctx.RequestAborted);
        return false;
    }

    public static void MapUpdateDoors(this IEndpointRouteBuilder app)
    {
        app.MapGet(UpdatePaths.Prefix, ctx => List(ctx)).ExcludeFromDescription();
        app.MapPost(UpdatePaths.Start, ctx => Start(ctx)).ExcludeFromDescription();
        app.MapGet(UpdatePaths.JobPattern, ctx => Job(ctx)).ExcludeFromDescription();
    }

    private static RequestScope Scope(HttpContext ctx)
    {
        var scope = ctx.RequestServices.GetRequiredService<RequestScope>();
        scope.Enter();
        scope.SetClient(ctx.RequestServices.GetRequiredService<IClientReader>().Read(ctx));
        return scope;
    }

    private static async Task Text(HttpContext ctx, int status, string json)
    {
        ctx.Response.StatusCode = status;
        ctx.Response.ContentType = "application/json; charset=utf-8";
        ctx.Response.Headers.CacheControl = "no-store";
        await ctx.Response.Body.WriteAsync(Encoding.UTF8.GetBytes(json), ctx.RequestAborted);
    }

    private static Task Refusal(HttpContext ctx, DoorRefusal f)
    {
        if (f.RetryAfter is { } wait) ctx.Response.Headers.RetryAfter = wait.ToString(System.Globalization.CultureInfo.InvariantCulture);
        return Text(ctx, f.Status, JsonSerializer.Serialize(new Dictionary<string, object> { ["error"] = new Dictionary<string, string> { ["code"] = f.Code, ["message"] = f.Message } }));
    }

    private static UpdateAsk Ask(HttpContext ctx, string? id)
    {
        var sub = ctx.Request.Headers[PersonSubs.Header].ToString();
        return new UpdateAsk(sub.Length > 0 ? sub : null, ConnectedApps.Current(ctx)?.Id ?? Guid.Empty, id);
    }

    private static async Task Answer<T>(HttpContext ctx, Base.Core.Result<DoorAnswer<T>> result, Func<T, string> write) where T : class
    {
        if (!result.Ok) { await Refusal(ctx, new DoorRefusal(500, "failed", "The request could not be handled.")); return; }
        if (result.Value.Refusal is { } no) { await Refusal(ctx, no); return; }
        await Text(ctx, 200, write(result.Value.Value!));
    }

    private static async Task List(HttpContext ctx) =>
        await Answer(ctx, await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<ReadUpdatesForApp>(), Ask(ctx, null), ctx.RequestAborted), ListJson);

    private static async Task Start(HttpContext ctx)
    {
        var appKey = ConnectedApps.Current(ctx)!.Id;
        if (!ctx.RequestServices.GetRequiredService<Hits>().Allow("updates-start:" + appKey.ToString("N"), UpdatePaths.StartsPerHour, TimeSpan.FromHours(1), out var seconds))
        {
            await Refusal(ctx, new DoorRefusal(429, "rate_limited", $"More than {UpdatePaths.StartsPerHour} starts an hour.", seconds));
            return;
        }
        string? id;
        if (ctx.Request.ContentLength is null or > UpdatePaths.BodyCap) { await Refusal(ctx, UpdateRefusals.BadRequest); return; }
        try
        {
            using var doc = await JsonDocument.ParseAsync(ctx.Request.Body, cancellationToken: ctx.RequestAborted);
            if (doc.RootElement.ValueKind != JsonValueKind.Object) { await Refusal(ctx, UpdateRefusals.BadRequest); return; }
            id = doc.RootElement.TryGetProperty("id", out var v) && v.ValueKind == JsonValueKind.String ? v.GetString() : null;
        }
        catch (Exception e) when (e is JsonException or InvalidOperationException) { await Refusal(ctx, UpdateRefusals.BadRequest); return; }          // InvalidOperationException: a string that is no text (a lone surrogate)
        if (id is { Length: > UpdateRules.MaxId } || id?.Contains('\0') == true) { await Refusal(ctx, UpdateRefusals.BadRequest); return; }
        // from here nothing hangs on the request: an order that went out keeps its job, whether the caller still waits or not
        var scope = Scope(ctx);
        var reserved = await scope.Run(ctx.RequestServices.GetRequiredService<ReserveUpdateForApp>(), Ask(ctx, id), CancellationToken.None);
        if (!reserved.Ok || reserved.Value.Refusal is not null) { await Answer(ctx, reserved, _ => ""); return; }
        var reservation = reserved.Value.Value!;
        if (reservation.Finished) { await JobId(ctx, reservation.Job.Id); return; }          // a second start of a finished one: its job, nothing is sent
        var sent = await ctx.RequestServices.GetRequiredService<UpdateSender>().SendAsync(reservation);
        var settled = await scope.Run(ctx.RequestServices.GetRequiredService<SettleUpdateForApp>(), new UpdateSettle(reservation, sent), CancellationToken.None);
        if (!settled.Ok) { await Refusal(ctx, UpdateRefusals.Failed); return; }
        if (sent.Refusal is { } no)
        {
            if (no.Code == UpdateRefusals.Changed.Code) ctx.RequestServices.GetRequiredService<UpdateWorker>().RefreshSoon();          // the list is made again at the next round
            await Refusal(ctx, no);
            return;
        }
        await JobId(ctx, reservation.Job.Id);
    }

    private static Task JobId(HttpContext ctx, Guid id) => Text(ctx, 200, JsonSerializer.Serialize(new Dictionary<string, string> { ["jobId"] = id.ToString("D") }));

    private static async Task Job(HttpContext ctx) =>
        await Answer(ctx, await Scope(ctx).Run(ctx.RequestServices.GetRequiredService<ReadUpdateJobForApp>(), Ask(ctx, (string?)ctx.Request.RouteValues["jobId"]), ctx.RequestAborted), JobJson);

    // ---- the answers, written by hand (no reflection JSON) ----

    internal static string ListJson(UpdateList list)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteStartArray("items");
            foreach (var i in list.Items) Item(w, i);
            w.WriteEndArray();
            if (list.CheckedAt is { } at) w.WriteString("checkedAt", at.ToString("O")); else w.WriteNull("checkedAt");
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }

    private static void Item(Utf8JsonWriter w, UpdateItem i)
    {
        w.WriteStartObject();
        w.WriteString("id", i.Id); w.WriteString("kind", i.Kind);
        if (i.MachineId is { } m) w.WriteString("machineId", m);
        w.WriteString("machine", i.Machine);
        if (i.App is { } app) w.WriteString("app", app);
        w.WriteString("name", i.Name);
        if (i.From is { } from) w.WriteString("from", from); else w.WriteNull("from");
        w.WriteString("to", i.To);
        w.WriteBoolean("security", i.Security); w.WriteBoolean("restart", i.Restart);
        if (i.Size is { } size) w.WriteNumber("size", size);
        w.WriteString("state", i.State);
        if (i.State == UpdateRules.Asks && i.AnswerUrl is { } url) w.WriteString("answerUrl", url);
        w.WriteBoolean("startable", UpdateRules.StartRefusal(i) is not ("not_yet" or "done"));          // false: no button (JulOS itself, a system app) or finished; a running one stays true
        if (i.JobId is { } job) w.WriteString("jobId", job);
        w.WriteEndObject();
    }

    internal static string JobJson(UpdateJob job)
    {
        using var ms = new MemoryStream();
        using (var w = new Utf8JsonWriter(ms))
        {
            w.WriteStartObject();
            w.WriteString("id", job.Id); w.WriteString("item", job.ItemId);
            w.WriteStartArray("steps");
            foreach (var s in job.Steps)
            {
                w.WriteStartObject();
                w.WriteString("key", s.Key); w.WriteString("state", s.State);
                w.WriteStartArray("lines");
                foreach (var l in s.Lines) { w.WriteStartObject(); w.WriteString("key", l.Key); w.WriteString("text", l.Text); w.WriteString("state", l.State); w.WriteEndObject(); }
                w.WriteEndArray();
                if (s.Done is { } d) w.WriteNumber("done", d);
                if (s.Total is { } t) w.WriteNumber("total", t);
                if (s.Unit is { } u) w.WriteString("unit", u);
                if (s.StartedAt is { } a) w.WriteString("startedAt", a.ToString("O"));
                if (s.EndedAt is { } e) w.WriteString("endedAt", e.ToString("O"));
                w.WriteEndObject();
            }
            w.WriteEndArray();
            if (job.State == UpdateRules.Running) w.WriteNull("outcome"); else w.WriteString("outcome", job.State);          // done, put_back or failed
            if (job.State != UpdateRules.Running && job.Outcome is { } code) w.WriteString("code", code);          // the fixed reason: ok, rolled_back, no_reconnect, lost, ...
            w.WriteNumber("fraction", UpdateSteps.Fraction(job.Steps));
            if (job.State == UpdateRules.Running && job.Asks)          // the docker app waits for the owner: not "running" on its own, and where to answer
            {
                w.WriteString("state", UpdateRules.Asks);
                if (job.PageUrl is { } page) w.WriteString("answerUrl", page);
            }
            w.WriteEndObject();
        }
        return Encoding.UTF8.GetString(ms.ToArray());
    }
}
