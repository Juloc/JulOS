using System.Net;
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
}
