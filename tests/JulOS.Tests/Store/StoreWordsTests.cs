using JulOS.Store;
using Microsoft.Extensions.DependencyInjection;
using Base.Ui;

namespace JulOS.Tests.Store;

/// <summary>Categories and the progress of a job are said in the person's language: the words of the data and of the docker app never decide the page.</summary>
public class StoreWordsTests
{
    [Fact]
    public void Both_languages_of_a_category_are_one_key_and_an_unknown_word_stays()
    {
        Assert.Equal(StoreCategories.Key("Files"), StoreCategories.Key("Dateien"));
        Assert.Equal("developer", StoreCategories.Key("Entwickler"));
        Assert.Equal("business", StoreCategories.Key("Unternehmen"));
        Assert.Equal("business", StoreCategories.Key("Firma"));
        Assert.Equal("fun", StoreCategories.Key("Spaß"));
        Assert.Equal(StoreCategories.Symbol("Files"), StoreCategories.Symbol("dateien"));
        Assert.Equal(StoreShelves.Tone("Files", "a"), StoreShelves.Tone("Dateien", "b"));
        Assert.Equal("Gardening", StoreCategories.Key("Gardening"));
        Assert.Null(StoreCategories.TextKey("Gardening"));
    }

    // every step the docker app names (its InstallRules), by the kind of the job
    [Theory]
    [InlineData("install", "catalog", "download")]
    [InlineData("install", "entry", "download")]
    [InlineData("install", "database", "setup")]
    [InlineData("install", "stack", "setup")]
    [InlineData("install", "check", "setup")]
    [InlineData("install", "start", "setup")]
    [InlineData("install", "address", "setup")]
    [InlineData("install", "oidc", "setup")]
    [InlineData("install", "link", "connect")]
    [InlineData("reinstall", "backup", "setup")]
    [InlineData("reinstall", "link", "setup")]
    [InlineData("connect", "address", "connect")]
    [InlineData("connect", "link", "connect")]
    [InlineData("connect", "restart", "connect")]
    [InlineData("uninstall", "address", "stop")]
    [InlineData("uninstall", "stop", "stop")]
    [InlineData("uninstall", "forget", "remove")]
    [InlineData("uninstall", "data", "remove")]
    [InlineData("uninstall", "something_new", "remove")]
    [InlineData("connect", "something_new", "connect")]
    [InlineData("install", "something_new", "setup")]
    public void Every_step_has_a_word_for_the_person(string kind, string key, string phase) => Assert.Equal(phase, StoreTimeline.Phase(kind, key));

    [Fact]
    public void An_install_shows_download_set_up_connect_done_and_nothing_later_counts_as_done()
    {
        var row = new InstallRow(Guid.Empty, "install", "todo", "Todo", null, null, null, false, "running", null, null, null, null, null,
            [new("catalog", "done", null), new("stack", "done", null), new("link", "run", null), new("start", "wait", null), new("address", "wait", null)], [], DateTimeOffset.UnixEpoch, null);
        var view = StoreTimeline.View(row, k => k, "");
        var json = view.ToJson();
        var at = new[] { "store.stepname.download", "store.stepname.setup", "store.stepname.connect", "store.stepname.done" }.Select(k => json.IndexOf(k, StringComparison.Ordinal)).ToList();
        Assert.All(at, i => Assert.True(i >= 0));
        Assert.Equal(at.Order(), at);
    }

    private static InstallRow Row(string kind, string state, params DockerStep[] steps) =>
        new(Guid.Empty, kind, "todo", "Todo", null, null, null, false, state, null, null, null, null, null, steps, [], DateTimeOffset.UnixEpoch, null);

    private static string[] Shown(InstallRow row) => [.. StoreTimeline.View(row, k => k, "").Steps.Select(s => s.Key + ":" + s.State)];

    [Theory]
    [InlineData("install", new[] { "download", "setup", "connect", "done" })]
    [InlineData("reinstall", new[] { "download", "setup", "done" })]
    [InlineData("connect", new[] { "connect", "done" })]
    [InlineData("uninstall", new[] { "stop", "remove", "done" })]
    public void All_phases_of_a_kind_stand_from_the_first_moment_and_only_their_state_changes(string kind, string[] phases)
    {
        var pressed = Shown(Row(kind, "running"));          // the row right after the press: the docker app has named nothing yet
        Assert.Equal(phases, pressed.Select(x => x.Split(':')[0]));
        Assert.Equal(["running", .. Enumerable.Repeat("wait", phases.Length - 1)], pressed.Select(x => x.Split(':')[1]));

        string[] named = kind switch { "uninstall" => ["address", "stop", "forget"], "connect" => ["address", "link", "restart"], "reinstall" => ["catalog", "stack", "start", "address"], _ => ["catalog", "database", "stack", "check", "link", "start", "address"] };
        var first = Shown(Row(kind, "running", [.. named.Select((k, i) => new DockerStep(k, i == 0 ? "run" : "wait", null)), new DockerStep("something_new", "wait", null)]));
        Assert.Equal(pressed, first);          // the first answer changes no line

        var finished = Shown(Row(kind, "done", [.. named.Select(k => new DockerStep(k, "done", null))]));
        Assert.Equal(phases.Select(p => p + ":done"), finished);
    }

    [Fact]
    public void A_phase_the_job_does_not_have_stays_quiet_and_a_failed_one_is_where_it_failed()
    {
        Assert.Equal(["download:wait", "setup:done", "connect:wait", "done:done"], Shown(Row("install", "done", new DockerStep("stack", "done", null), new DockerStep("start", "done", null))));          // a foreign app: nothing to download, nothing to link
        Assert.Equal(["download:done", "setup:failed", "connect:wait", "done:wait"], Shown(Row("install", "failed", new DockerStep("catalog", "done", null), new DockerStep("stack", "failed", null), new DockerStep("link", "wait", null))));
    }

    [Fact]
    public void The_docker_apps_own_figure_counts_else_the_finished_phases()
    {
        var row = Row("install", "running", new DockerStep("catalog", "done", null), new DockerStep("stack", "run", null), new DockerStep("link", "wait", null));
        Assert.Equal(33, StoreTimeline.Percent(row));
        Assert.Equal(70, StoreTimeline.Percent(row with { Percent = 70 }));
    }

    [Fact]
    public async Task Every_category_and_phase_has_its_text_in_both_languages()
    {
        await using var h = await StoreHost.StartAsync();
        var catalog = h.Links.Centre.Kit.App.Services.GetRequiredService<TextCatalog>();
        string[] phases = ["download", "setup", "connect", "done", "stop", "remove"];
        var keys = StoreCategories.Keys.Select(k => "store.cat." + k).Concat(phases.SelectMany(p => new[] { "store.stepname." + p, "store.stepname." + p + ".n" })).ToList();
        Assert.Empty(from language in new[] { "de", "en" } from key in keys where !catalog.For(language).Has(key) select language + " " + key);
    }
}
