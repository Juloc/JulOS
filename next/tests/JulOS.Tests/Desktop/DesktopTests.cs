using System.Net;
using JulOS.Desktop;
using JulOS.Tests.Access;
using JulOS.Tests.Import;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Desktop;

/// <summary>
/// The desktop at <c>/</c> (step 5, decision 62) on the imported made-up install with a second app: the grid is a list of links without script, a person sees the apps they have a role in (the owner every app that is on), the page lets a window frame exactly the origins JulOS
/// holds, a form of the desk is handed to <c>ChangeDesk</c> and "my apps" is a page of its own. Nobody here is real (SEC-06).
/// </summary>
public class DesktopTests
{
    private static async Task<AccessHost> StartAsync()
    {
        var a = await AccessHost.StartAsync();
        await a.Host.Kit.App.Services.GetRequiredService<DeskMemory>().LoadAsync(a.Host.Data, CancellationToken.None);          // what the worker does within 20 seconds
        return a;
    }

    [Fact]
    public async Task Without_script_the_desk_shows_the_apps_of_the_person_as_links_and_the_owner_sees_every_app_that_is_on()
    {
        await using var a = await StartAsync();
        var member = await a.GetAsync("/", a.Member);
        Assert.Equal(HttpStatusCode.OK, member.Status);
        Assert.Contains("href=\"https://app.example.com/\"", member.Html);
        Assert.DoesNotContain("https://second.example.com/", member.Html);
        Assert.DoesNotContain("Blocked App", member.Html);
        Assert.DoesNotContain("href=\"/centre\"", member.Html);                       // the centre and the store are the owner's tiles
        Assert.Contains("href=\"/approvals\"", member.Html);

        var owner = await a.GetAsync("/", a.Owner);
        Assert.Contains("href=\"https://app.example.com/\"", owner.Html);
        Assert.Contains("href=\"https://second.example.com/\"", owner.Html);
        Assert.Contains("href=\"/centre\"", owner.Html);
        Assert.DoesNotContain("Blocked App", owner.Html);
    }

    [Fact]
    public async Task A_window_may_frame_the_origins_JulOS_holds_and_no_others()
    {
        await using var a = await StartAsync();
        using var request = new HttpRequestMessage(HttpMethod.Get, "/");
        request.Headers.Add("Cookie", Base.Service.Cookies.SessionName(new Base.Service.AppId(JulOSHost.AppIdValue), https: false) + "=" + a.Owner);
        using var response = await a.Host.Client.SendAsync(request);
        var csp = string.Join(" ", response.Headers.GetValues("Content-Security-Policy"));
        var frame = csp.Split(';').Select(p => p.Trim()).Single(p => p.StartsWith("frame-src", StringComparison.Ordinal));
        Assert.Contains("https://app.example.com", frame);
        Assert.Contains("https://second.example.com", frame);
        Assert.DoesNotContain("*", frame);
        Assert.DoesNotContain("evil", frame);
    }

    [Fact]
    public async Task A_form_of_the_desk_is_handed_to_ChangeDesk_and_comes_back_to_the_desk()
    {
        await using var a = await StartAsync();
        var done = await a.PostAsync("/", a.Member, null, ("kind", "pin"), ("value", "julos.hosts"));
        Assert.Equal(HttpStatusCode.SeeOther, done.Status);
        Assert.Equal("/", done.Location);
        Assert.Equal(1, await a.Host.CountAsync("select count(*) from user_settings where user_id = $1 and key = 'desk.pinned'", OldInstall.MemberId));
        var wrong = await a.PostAsync("/", a.Member, null, ("kind", "nonsense"));
        Assert.NotEqual(HttpStatusCode.SeeOther, wrong.Status);
    }

    [Fact]
    public async Task My_apps_is_a_page_of_its_own_with_the_menu_around_it()
    {
        await using var a = await StartAsync();
        var page = await a.GetAsync("/apps", a.Member);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("Test App", page.Html);
        Assert.Contains("href=\"/apps\"", page.Html);
    }
}
