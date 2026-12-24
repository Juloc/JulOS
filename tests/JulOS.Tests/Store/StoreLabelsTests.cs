using System.Net;
using Base.Data;
using JulOS.Store;

namespace JulOS.Tests.Store;

/// <summary>Names per language (decision 156): <c>labels</c> where the store shows an app's name, the plain <c>label</c> where none is given; an app is never recognised by it. Every name is made up (SEC-06).</summary>
public class StoreLabelsTests
{
    private static async Task<StoreHost> StartAsync(object labels)
    {
        var h = await StoreHost.StartAsync();
        h.Docker.Catalog.Add(("files", "Files", "1.0.0", false, "home", 0, null));
        h.Docker.Extras["files"] = new() { ["labels"] = labels };
        return h;
    }

    private static Task GermanAsync(StoreHost h) =>
        h.Links.Centre.Data.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'lang', '\"de\"') on conflict (user_id, key) do update set value = excluded.value", CancellationToken.None, Import.OldInstall.OwnerId);

    private static async Task<string> TextAsync(StoreHost h, string path) => WebUtility.HtmlDecode((await h.GetAsync(path)).Html);

    [Fact]
    public async Task The_store_shows_the_name_of_the_persons_language_and_stores_the_plain_one()
    {
        await using var h = await StartAsync(new { de = "Dateiablage", en = "File shelf" });
        Assert.Contains(">File shelf<", await TextAsync(h, "/store"));
        await GermanAsync(h);
        var store = await TextAsync(h, "/store");
        Assert.Contains(">Dateiablage<", store);
        Assert.DoesNotContain("File shelf", store);
        Assert.Contains(">Dateiablage<", await TextAsync(h, "/store/files/install"));
        // searching finds it by either name
        Assert.Contains("Dateiablage", await TextAsync(h, "/store?q=shelf"));

        // the job and its row keep the plain label; the pages show the name
        StoreHost.JobIdOf(await h.PostAsync("/store/files/install", ("host", "files.example.com"), ("reach", "home")));
        Assert.Equal("Files", await h.Links.Centre.Data.ScalarAsync<string>("select label from store_installs", CancellationToken.None));
        Assert.Contains("Dateiablage", await TextAsync(h, "/store/admin"));
        h.Docker.Jobs.Values.Single().Outcome = "ok";
        await h.PollAsync();
        h.Docker.Installed.Add("files");
        var id = await h.Links.Centre.Data.ScalarAsync<Guid>("select id from store_installs", CancellationToken.None);
        foreach (var path in new[] { "/store/installed", "/store/installed/part", "/store/files/install", $"/store/installs/{id:D}/card", "/store/files/uninstall" })
        {
            var page = await TextAsync(h, path);
            Assert.Contains("Dateiablage", page);
            Assert.DoesNotContain(">Files<", page);
        }
    }

    [Fact]
    public async Task A_language_without_a_name_shows_the_plain_label()
    {
        await using var h = await StartAsync(new { de = "Dateiablage" });
        var store = await TextAsync(h, "/store");
        Assert.Contains(">Files<", store);
        Assert.DoesNotContain("Dateiablage", store);
    }

    [Theory]
    [InlineData("""{"labels":{"de":5,"en":""}}""")]
    [InlineData("""{"labels":"Files"}""")]
    [InlineData("""{"labels":{"de":"a\u0007b","en":"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa"}}""")]
    public void A_name_that_is_odd_is_none(string entry) => Assert.Null(DockerSession.LabelsOf(System.Text.Json.JsonDocument.Parse(entry).RootElement));
}
