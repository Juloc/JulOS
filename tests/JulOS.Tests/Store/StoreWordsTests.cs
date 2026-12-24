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
    [InlineData("connect", "address", "connect")]
    [InlineData("connect", "link", "connect")]
    [InlineData("connect", "restart", "connect")]
    [InlineData("uninstall", "address", "stop")]
    [InlineData("uninstall", "stop", "stop")]
    [InlineData("uninstall", "forget", "remove")]
    [InlineData("uninstall", "data", "data")]
    [InlineData("install", "something_new", "work")]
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
        Assert.DoesNotContain("store.stepname.work", json);
    }

    [Fact]
    public async Task Every_category_and_phase_has_its_text_in_both_languages()
    {
        await using var h = await StoreHost.StartAsync();
        var catalog = h.Links.Centre.Kit.App.Services.GetRequiredService<TextCatalog>();
        string[] phases = ["download", "setup", "connect", "done", "stop", "remove", "data", "work"];
        var keys = StoreCategories.Keys.Select(k => "store.cat." + k).Concat(phases.SelectMany(p => new[] { "store.stepname." + p, "store.stepname." + p + ".n" })).ToList();
        Assert.Empty(from language in new[] { "de", "en" } from key in keys where !catalog.For(language).Has(key) select language + " " + key);
    }
}
