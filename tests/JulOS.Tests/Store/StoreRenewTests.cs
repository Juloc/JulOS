using System.Net;
using Base.Data;
using JulOS.Store;

namespace JulOS.Tests.Store;

/// <summary>A renew writes an app's stack file anew: none is started until the docker app says, at the top of its list and at that very read, that it keeps what a person changed.</summary>
public class StoreRenewTests
{
    private const string Waits = "The Docker app has to be updated first, so that your settings are kept.";

    private static int Starts(StoreHost h) => h.Docker.Requests.Count(r => r.Method == HttpMethod.Post && r.Path.EndsWith("/installs", StringComparison.Ordinal));

    private static async Task<StoreHost> InstalledAsync()
    {
        var h = await StoreHost.StartAsync();
        h.Docker.Installed.Add("todo");
        h.Docker.Addresses["todo"] = "https://todo.example.com";
        h.Docker.Extras["todo"] = new() { ["runningVersion"] = "1.0.0" };
        return h;
    }

    [Theory]
    [InlineData(null, false)]
    [InlineData(false, false)]
    [InlineData("true", false)]
    [InlineData(true, true)]
    public async Task Only_the_word_true_lets_a_post_start_a_renew(object? said, bool starts)
    {
        await using var h = await InstalledAsync();
        h.Docker.RenewKeeps = said;

        var answer = await h.PostAsync("/store/todo/reinstall");

        Assert.Equal(starts ? 1 : 0, Starts(h));
        if (!starts) Assert.Contains(Waits, answer.Html);
        var list = (await h.GetAsync("/store/installed")).Html;
        Assert.Equal(!starts, list.Contains("title=\"" + Waits + "\"", StringComparison.Ordinal));          // the key in its place, off, says why
    }

    [Fact]
    public async Task A_word_inside_an_app_counts_for_nothing_and_an_old_answer_is_never_remembered()
    {
        await using var h = await InstalledAsync();
        h.Docker.RenewKeeps = null;
        h.Docker.Extras["todo"]["renewKeeps"] = true;
        await h.PostAsync("/store/todo/reinstall");
        Assert.Equal(0, Starts(h));

        h.Docker.RenewKeeps = true;
        h.Docker.Extras["todo"]["renewKeeps"] = false;
        Assert.DoesNotContain(Waits, (await h.GetAsync("/store/installed")).Html);
        h.Docker.RenewKeeps = null;          // the docker app went back to a version without the word: off at the next read
        await h.PostAsync("/store/todo/reinstall");
        Assert.Equal(0, Starts(h));
        Assert.Contains(Waits, (await h.GetAsync("/store/installed")).Html);
    }

    [Fact]
    public async Task Update_all_is_refused_and_its_worker_stops_when_the_word_goes_in_between()
    {
        await using var h = await InstalledAsync();
        h.Docker.Installed.Add("calendar");
        h.Docker.Extras["calendar"] = new() { ["runningVersion"] = "0.0.1" };

        h.Docker.RenewKeeps = false;
        await h.PostAsync("/store/installed");
        Assert.Equal(0, Starts(h));

        h.Docker.RenewKeeps = true;
        var answer = await h.PostAsync("/store/installed", ("_confirms", UpdateAll.Purpose));
        Assert.Equal(HttpStatusCode.SeeOther, answer.Status);
        Assert.Equal(1, Starts(h));
        h.Docker.RenewKeeps = false;
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        await h.PollAsync();
        await h.PollAsync();
        h.Docker.RenewKeeps = true;
        await h.PollAsync();
        Assert.Equal(1, Starts(h));          // the rest of the list is dropped, not kept for later
    }

    [Theory]
    [InlineData("own_changes", "changes of your own")]
    [InlineData("database_major", "new major version")]
    [InlineData("not_newer", "A newer version is running already.")]
    [InlineData("not_released", "Not released yet.")]
    public async Task A_refused_order_is_said_on_the_job_page_and_in_the_history(string code, string words)
    {
        await using var h = await InstalledAsync();
        h.Docker.RefuseStart = code;
        if (code == "own_changes") h.Docker.RefusedChanges = new[] { "port 8080 <b>added</b>", new string('x', 300) };

        var job = StoreHost.JobIdOf(await h.PostAsync("/store/todo/reinstall"));

        var page = (await h.GetAsync("/store/installs/" + job)).Html;
        Assert.Contains(words, page);
        Assert.Contains(words, (await h.GetAsync("/store/admin")).Html);
        Assert.Contains(words, (await h.GetAsync("/store/installed")).Html);
        if (code != "own_changes") return;
        Assert.Contains("port 8080 &lt;b&gt;added&lt;/b&gt;", page);
        Assert.DoesNotContain("<b>added", page);
        Assert.DoesNotContain(new string('x', 201), page);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.GetAsync("/store/installs/" + job, h.Member)).Status);
    }

    [Fact]
    public async Task A_version_that_is_not_released_is_said_at_the_start_and_starts_nothing()
    {
        await using var h = await InstalledAsync();
        h.Docker.RefuseStart = "not_released";
        // an install: no job, no row, the sentence
        var answer = await h.PostAsync("/store/notes/install", ("host", "notes.example.com"), ("reach", "home"));
        Assert.Contains("Not released yet.", answer.Html);
        Assert.Empty(h.Docker.Jobs);
        // a single update: said under its key, in the row, and no word of a repair
        await h.PostAsync("/store/todo/reinstall");
        Assert.Matches("class=\"jk-say\"[^>]*>Not released yet\\.<", (await h.GetAsync("/store")).Html);
        var history = (await h.GetAsync("/store/admin")).Html;
        Assert.Contains("Updating Todo failed", history);
        Assert.DoesNotContain("Repairing", history);
    }

    [Fact]
    public async Task Update_all_goes_on_after_a_version_that_is_not_released()
    {
        await using var h = await InstalledAsync();
        foreach (var app in new[] { "calendar", "notes" })
        {
            h.Docker.Installed.Add(app);
            h.Docker.Extras[app] = new() { ["runningVersion"] = "0.0.1" };
        }
        if (h.Docker.Catalog.All(a => a.Id != "calendar")) h.Docker.Catalog.Add(("calendar", "Calendar", "2.0.0", false, "home", 0, null));
        // the middle one of the three in the order of the list
        var order = h.Docker.Catalog.Where(a => h.Docker.Installed.Contains(a.Id)).Select(a => a.Id).ToList();
        Assert.Equal(3, order.Count);
        h.Docker.RefuseStartOf[order[1]] = "not_released";

        await h.PostAsync("/store/installed", ("_confirms", UpdateAll.Purpose));
        foreach (var _ in Enumerable.Range(0, 4))
        {
            foreach (var job in h.Docker.Jobs.Values.Where(j => j.Outcome is null)) job.Outcome = "ok";
            h.Links.Centre.Clock.Advance(TimeSpan.FromSeconds(5));
            await h.PollAsync();
        }

        // the first and the last ran; the middle one has its row with the refusal
        Assert.Equal(new[] { order[0], order[2] }.Order(), h.Docker.Jobs.Values.Select(j => j.App).Order());
        Assert.Equal("not_released", await h.Links.Centre.Data.ScalarAsync<string>("select outcome from store_installs where app = $1", CancellationToken.None, order[1]));
    }
}
