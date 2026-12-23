using System.Net;

namespace JulOS.Tests.Store;

/// <summary>The tap on "Grant" never ends silently: with nothing to give the page says so and offers to load the list again.</summary>
public class StoreGrantNothingTests
{
    [Fact]
    public async Task With_nothing_to_grant_the_tap_says_so_and_offers_the_list_again()
    {
        await using var h = await StoreHost.StartAsync();
        StoreHost.JobIdOf(await h.PostAsync("/store/todo/install", ("host", "todo.example.com"), ("reach", "home")));
        await h.Links.InstallAsync(h.SentCode());
        h.Docker.Installed.Add("todo");
        h.Docker.Addresses["todo"] = "https://todo.example.com";

        var answer = await h.PostAsync("/store/todo/grant");

        Assert.NotEqual(HttpStatusCode.SeeOther, answer.Status);
        Assert.Contains("Todo already has every right the store knows.", answer.Html);
        Assert.Contains("Load the list again", answer.Html);
        Assert.Contains(StoreHost.DockerOrigin + "/install/sources", answer.Html);
        Assert.Equal(0, await h.Links.CountAsync("select count(*) from account_audit where event = 'store.grant'"));
    }
}
