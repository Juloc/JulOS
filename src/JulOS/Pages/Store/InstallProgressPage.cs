using System.Text;
using Base.Service;
using Base.Ui;
using JulOS.Hub;

namespace JulOS.Store;

/// <summary>The old progress page (decision 150): the job now stands on the app's own page, so this address leads there. The owner of the centre alone; one service call.</summary>
[Page("/store/installs/{id:guid}", HubPermissions.Centre)]
public sealed class InstallProgressPage(ReadInstall read) : Page
{
    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        c.Redirect("/store/" + Uri.EscapeDataString(result.Value.Row.App) + "/install?job=" + result.Value.Row.Id.ToString("D"));
    }

    public override void Define(PageBody page) { }
}

/// <summary>The steps of a job as JSON, what the timeline of the app's page asks every two seconds while it runs (base <c>StepTimeline</c>). The owner of the centre alone, the same read as the page.</summary>
[Page("/store/installs/{id:guid}/timeline", HubPermissions.Centre)]
public sealed class InstallTimelinePage(ReadInstall read, TextCatalog texts, JulOS.Desktop.DeskMemory desk) : Page
{
    public override async ValueTask Load(PageContext c)
    {
        var result = await c.Run(read, c.RouteGuid("id") ?? Guid.Empty);
        if (!result.Ok) { c.Fail(result.Error!); return; }
        var words = texts.For(c.Caller!.Language, c.Request.Headers.AcceptLanguage);
        string Word(string key) => System.Net.WebUtility.HtmlDecode(Encoding.UTF8.GetString(words.Get(key)));
        var row = result.Value.Row.In(words.Language, desk.NamesOf(result.Value.Row.App));
        var (key, values) = StoreTimeline.Outcome(row);
        var line = row is { State: "failed", Why: { } why } ? why : values.Aggregate(Word(key), (text, v) => text.Replace("{" + v.Item1 + "}", v.Item2, StringComparison.Ordinal));
        c.File(new JsonAnswer(StoreTimeline.View(row, Word, line).ToJson()));
    }

    public override void Define(PageBody page) { }

    private sealed class JsonAnswer(string json) : IFileAnswer
    {
        public async Task ExecuteAsync(HttpContext ctx)
        {
            var bytes = Encoding.UTF8.GetBytes(json);
            ctx.Response.ContentType = "application/json; charset=utf-8";
            ctx.Response.Headers["X-Content-Type-Options"] = "nosniff";
            ctx.Response.Headers.CacheControl = "no-store";
            ctx.Response.ContentLength = bytes.Length;
            await ctx.Response.Body.WriteAsync(bytes, ctx.RequestAborted);
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
