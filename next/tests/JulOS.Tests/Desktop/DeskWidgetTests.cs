using System.Net;
using Base.Service;
using JulOS.Tests.Hub;
using JulOS.Tests.Import;
using JulOS.Tests.Tools;

namespace JulOS.Tests.Desktop;

/// <summary>JulOS's own widgets of the desk (step 5d, decision 69): a bare page of the exact tile for each, the person's OWN rows, declared in <c>/api/about</c> and offered by the picker. Nobody here is real (SEC-06).</summary>
public class DeskWidgetTests
{
    private static async Task<(HttpStatusCode Status, string Html)> GetAsync(IssuerHost host, string path, string? session)
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        if (session is not null) request.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: false) + "=" + session);
        request.Headers.Add("Accept-Language", "en");
        using var response = await host.Client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync());
    }

    [Fact]
    public async Task The_approvals_tile_counts_the_requests_that_wait_for_the_person_and_nobody_elses()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        await h.ProposeAsync("save_item", "{\"title\":\"one\"}");
        await h.ProposeAsync("save_item", "{\"title\":\"two\"}");
        var member = await h.PersonAsync(OldInstall.MemberId);
        var mine = await member.HtmlAsync("/widgets/approvals?size=1x1");
        Assert.Contains("<b>2</b>", mine);
        Assert.Contains("waiting for you", mine);
        Assert.Contains("wg-s-1x1", mine);
        var wide = await member.HtmlAsync("/widgets/approvals?size=2x1");
        Assert.Contains("wg-s-2x1", wide);
        Assert.Contains("0 answered", wide);
        var other = await (await h.PersonAsync(OldInstall.OwnerId)).HtmlAsync("/widgets/approvals?size=1x1");
        Assert.Contains("<b>0</b>", other);
        Assert.NotEqual(HttpStatusCode.OK, (await GetAsync(h.Centre, "/widgets/approvals", null)).Status);          // no session, no tile
    }

    [Fact]
    public async Task The_machines_tile_lists_the_machines_of_the_person_only_and_an_unknown_size_is_the_first_one()
    {
        await using var host = await IssuerHost.StartAsync(hosts: true);
        var member = await host.SessionOfAsync(OldInstall.MemberId);
        var large = await GetAsync(host, "/widgets/hosts?size=2x2", member);
        Assert.Equal(HttpStatusCode.OK, large.Status);
        Assert.Contains("Test Server", large.Html);
        Assert.Contains("Test Bare", large.Html);
        Assert.DoesNotContain("Test Desktop", large.Html);                        // the owner's machine
        Assert.Contains("wg-s-2x2", large.Html);
        var odd = await GetAsync(host, "/widgets/hosts?size=2x1", member);
        Assert.Contains("wg-s-1x1", odd.Html);                                    // this tile has no 2x1: its first size
        Assert.Contains("<b>0</b>", odd.Html);                                    // no agent is connected in this test
        Assert.NotEqual(HttpStatusCode.OK, (await GetAsync(host, "/widgets/hosts", null)).Status);
    }

    [Fact]
    public async Task The_widgets_are_told_in_about_and_offered_by_the_picker_of_the_desk()
    {
        await using var host = await IssuerHost.StartAsync();
        var about = await host.Client.GetStringAsync("/api/about");
        Assert.Contains("/widgets/approvals", about);
        Assert.Contains("/widgets/hosts", about);
        Assert.DoesNotContain("Session", about);                                  // the permission is never told
        var owner = await host.SessionOfAsync(OldInstall.OwnerId);
        var picker = await GetAsync(host, "/?widgets=1", owner);
        Assert.Contains("AI approvals", picker.Html);
        Assert.Contains("Machines", picker.Html);
    }
}
