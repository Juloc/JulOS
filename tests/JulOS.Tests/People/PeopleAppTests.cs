using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using Base.Ui;
using Base.Web.Notifications;
using JulOS.Access;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;
using JulOS.People;
using JulOS.Tests.Access;
using JulOS.Tests.Import;

namespace JulOS.Tests.People;

/// <summary>The people app (/persons): who may use it, what its switches, answers and invitation change, and the pure rules of its addresses. On the imported made-up install with a second app.</summary>
public class PeopleAppTests
{
    private static string Person(Guid id) => $"/persons/{id}";

    private static (string, string)[] Switch(Guid app, string defaultRole, bool on) =>
        on ? [("do", "app"), ("app", app.ToString()), ("default", defaultRole), ("on", "1")] : [("do", "app"), ("app", app.ToString()), ("default", defaultRole)];

    private static (string, string)[] Answer(string what, Guid user, Guid app) => [("do", what), ("app", app.ToString()), ("user", user.ToString())];

    private static async Task AskAsync(AccessHost a, string session) =>
        Assert.Equal(HttpStatusCode.OK, (await a.PostAsync($"/oidc/no-access?client_id={AccessHost.SecondClient}", session, null)).Status);

    [Fact]
    public async Task A_member_another_administrator_and_a_stranger_are_refused_on_every_page_and_action()
    {
        await using var a = await AccessHost.StartAsync();
        var admin = await a.Host.Kit.AddPersonAsync("second-admin", "admin");
        var guest = OldInstall.GuestId;
        var session = await a.Host.SessionOfAsync(guest);
        await AskAsync(a, session);

        var pages = new[] { "/persons", Person(guest), Person(OldInstall.OwnerId), Person(guest) + "/history", PersonAppOffPage.Address(guest, AccessHost.SecondId) };
        var posts = new (string, (string, string)[])[]
        {
            ("/persons", Answer("allow", guest, AccessHost.SecondId)),
            ("/persons", Answer("refuse", guest, AccessHost.SecondId)),
            (Person(guest), Switch(AccessHost.SecondId, "viewer", true)),
            (Person(guest), [("do", "end"), ("session", Guid.NewGuid().ToString())]),
            (Person(guest), [("do", "endall")]),
            ($"/persons/undo/{AccessHost.SecondId}/{guest}/allow", []),
            ($"/persons/answer/{AccessHost.SecondId}/{guest}/allow", []),
            ($"/persons/answer/{AccessHost.SecondId}/{guest}/refuse", []),
        };
        foreach (var (token, id) in new[] { (a.Member, OldInstall.MemberId), (admin.Token, admin.Id) })
        {
            foreach (var path in pages) Assert.Equal(HttpStatusCode.Forbidden, (await a.GetAsync(path, token)).Status);
            foreach (var (path, fields) in posts) Assert.Equal(HttpStatusCode.Forbidden, (await a.PostAsync(path, token, id, fields)).Status);
        }
        foreach (var path in pages) Assert.NotEqual(HttpStatusCode.OK, (await a.GetAsync(path, null)).Status);
        foreach (var (path, fields) in posts) Assert.NotEqual(HttpStatusCode.OK, (await a.PostAsync(path, null, null, fields)).Status);

        Assert.Equal(1, await a.Host.CountAsync("select count(*) from app_requests"));
        Assert.DoesNotContain(await a.RolesOfAsync("test-guest"), r => r.StartsWith("Second App", StringComparison.Ordinal));
        Assert.Equal(1, await a.Host.CountAsync($"select count(*) from sessions where user_id = '{guest}'"));
    }

    [Fact]
    public async Task The_owners_own_access_cannot_be_taken_away()
    {
        await using var a = await AccessHost.StartAsync();
        var other = await a.Host.SessionOfAsync(OldInstall.OwnerId);
        var page = await a.GetAsync(Person(OldInstall.OwnerId), a.Owner);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.DoesNotContain("role=\"switch\"", page.Html);
        Assert.DoesNotContain($"/people/{OldInstall.OwnerId}/block", page.Html);
        Assert.DoesNotContain($"/people/{OldInstall.OwnerId}/delete", page.Html);

        var rows = await a.Host.CountAsync($"select count(*) from oidc_roles where user_id = '{OldInstall.OwnerId}'");
        await a.OwnerPostAsync(Person(OldInstall.OwnerId), Switch(AccessHost.SecondId, "viewer", true));
        await a.OwnerPostAsync(Person(OldInstall.OwnerId), Switch(AccessHost.SecondId, "viewer", false));
        Assert.Equal(rows, await a.Host.CountAsync($"select count(*) from oidc_roles where user_id = '{OldInstall.OwnerId}'"));
        Assert.NotEqual(HttpStatusCode.SeeOther, (await a.OwnerPostAsync($"/people/{OldInstall.OwnerId}/block")).Status);

        // signing out everywhere keeps the device in use
        Assert.Equal(HttpStatusCode.SeeOther, (await a.OwnerPostAsync(Person(OldInstall.OwnerId), ("do", "endall"))).Status);
        Assert.Equal(HttpStatusCode.OK, (await a.GetAsync("/persons", a.Owner)).Status);
        Assert.NotEqual(HttpStatusCode.OK, (await a.GetAsync("/persons", other)).Status);
        Assert.Equal("active", await a.StateOfAsync("test-owner"));
    }

    [Fact]
    public async Task A_switch_gives_and_takes_exactly_one_role_and_ends_the_sessions_in_that_app()
    {
        await using var a = await AccessHost.StartAsync();
        var before = await a.RolesOfAsync("test-member");

        var on = await a.OwnerPostAsync(Person(OldInstall.MemberId), Switch(AccessHost.SecondId, "viewer", true));
        Assert.Equal(HttpStatusCode.SeeOther, on.Status);
        Assert.Equal(before.Append("Second App=viewer").Order(), await a.RolesOfAsync("test-member"));
        Assert.StartsWith(AccessHost.SecondReturn + "?code=", await a.ToSecondAppAsync(a.Member));
        Assert.Contains("role=\"switch\"", (await a.GetAsync(Person(OldInstall.MemberId), a.Owner)).Html);

        // off asks first: nothing is taken until the question is answered
        var off = await a.OwnerPostAsync(Person(OldInstall.MemberId), Switch(AccessHost.SecondId, "viewer", false));
        var question = PersonAppOffPage.Address(OldInstall.MemberId, AccessHost.SecondId);
        Assert.Equal(question, off.Location);
        Assert.Equal(before.Append("Second App=viewer").Order(), await a.RolesOfAsync("test-member"));
        Assert.Equal(HttpStatusCode.OK, (await a.GetAsync(question, a.Owner)).Status);
        Assert.Equal(HttpStatusCode.SeeOther, (await a.OwnerPostAsync(question)).Status);
        Assert.Equal(before, await a.RolesOfAsync("test-member"));
        Assert.Equal(HttpStatusCode.SeeOther, (await a.GetAsync(question, a.Owner)).Status);          // nothing left to take: back to the person
        Assert.StartsWith("/oidc/no-access", await a.ToSecondAppAsync(a.Member));
        Assert.Equal(1, await a.Host.CountAsync("select count(*) from account_audit where event = 'oidc.role.remove'"));
    }

    [Fact]
    public async Task Undo_restores_the_state_before_an_allow_and_before_a_refuse_and_a_refused_request_can_be_asked_again()
    {
        await using var a = await AccessHost.StartAsync();
        var guest = await a.Host.SessionOfAsync(OldInstall.GuestId);
        await AskAsync(a, guest);
        var before = await a.RolesOfAsync("test-guest");
        var undo = $"/persons/undo/{AccessHost.SecondId}/{OldInstall.GuestId}/";

        var allowed = await a.OwnerPostAsync("/persons", Answer("allow", OldInstall.GuestId, AccessHost.SecondId));
        Assert.Equal(HttpStatusCode.SeeOther, allowed.Status);
        Assert.Contains("did=allow", allowed.Location);
        Assert.Contains("Second App=viewer", await a.RolesOfAsync("test-guest"));
        Assert.Equal(1, await a.Host.CountAsync($"select count(*) from notifications where user_id = '{OldInstall.GuestId}'"));
        Assert.Contains("Undo", (await a.GetAsync(allowed.Location!, a.Owner)).Html);
        Assert.Equal(HttpStatusCode.SeeOther, (await a.OwnerPostAsync(undo + "allow")).Status);
        Assert.Equal(before, await a.RolesOfAsync("test-guest"));
        Assert.Equal(1, await a.Host.CountAsync("select count(*) from app_requests"));
        // the address of the answer says nothing any more: the request waits again
        Assert.DoesNotContain("may now use", (await a.GetAsync(allowed.Location!, a.Owner)).Html);

        Assert.Equal(HttpStatusCode.SeeOther, (await a.OwnerPostAsync("/persons", Answer("refuse", OldInstall.GuestId, AccessHost.SecondId))).Status);
        Assert.Equal(0, await a.Host.CountAsync("select count(*) from app_requests"));
        Assert.Equal(1, await a.Host.CountAsync("select count(*) from app_request_refusals"));
        Assert.Equal(HttpStatusCode.SeeOther, (await a.OwnerPostAsync(undo + "refuse")).Status);
        Assert.Equal(1, await a.Host.CountAsync("select count(*) from app_requests"));
        Assert.Equal(0, await a.Host.CountAsync("select count(*) from app_request_refusals"));

        // turned away for good: after the 24 hours the person may ask again
        Assert.Equal(HttpStatusCode.SeeOther, (await a.OwnerPostAsync("/persons", Answer("refuse", OldInstall.GuestId, AccessHost.SecondId))).Status);
        a.Host.Clock.Advance(TimeSpan.FromHours(25));
        await AskAsync(a, await a.Host.SessionOfAsync(OldInstall.GuestId));
        Assert.Equal(1, await a.Host.CountAsync("select count(*) from app_requests"));
    }

    private static async Task AnnounceAsync(AccessHost a)
    {
        var sp = a.Host.Kit.App.Services;
        await new RequestNoticeWorker(sp.GetRequiredService<IServiceScopeFactory>(), sp.GetRequiredService<ReadRequestNotices>(), sp.GetRequiredService<MarkRequestAnnounced>(), sp.GetRequiredService<Notifier>(), sp.GetRequiredService<TextCatalog>(),
            NullLogger<RequestNoticeWorker>.Instance).RoundAsync(CancellationToken.None);
    }

    private static Task<long> ButtonsAsync(AccessHost a) => a.Host.CountAsync($"select count(*) from notifications where user_id = '{OldInstall.OwnerId}' and kind = 'access' and actions is not null");

    [Theory]
    [InlineData("allow", true)]
    [InlineData("refuse", false)]
    public async Task The_buttons_of_the_notification_answer_the_request_and_go(string what, bool allowed)
    {
        await using var a = await AccessHost.StartAsync();
        await AskAsync(a, await a.Host.SessionOfAsync(OldInstall.GuestId));
        await AnnounceAsync(a);
        Assert.Equal(1, await ButtonsAsync(a));
        var path = $"/persons/answer/{AccessHost.SecondId}/{OldInstall.GuestId}/{what}";

        // one press, with the very fields the button in the bell's list sends: it is the confirmation of the step, so nothing asks "Really?"
        var fields = Fields((await a.GetAsync("/notifications", a.Owner)).Html, path);
        var done = await a.PostAsync(path, a.Owner, null, fields);
        Assert.Equal(HttpStatusCode.SeeOther, done.Status);
        Assert.Equal("/notifications", done.Location);
        Assert.Equal(allowed, (await a.RolesOfAsync("test-guest")).Contains("Second App=viewer"));
        Assert.Equal(0, await a.Host.CountAsync("select count(*) from app_requests"));
        Assert.Equal(0, await ButtonsAsync(a));

        // pressed again (another tab, a toast that is still there): no error page
        Assert.Equal(HttpStatusCode.SeeOther, (await a.PostAsync(path, a.Owner, null, fields)).Status);
    }

    /// <summary>The hidden fields of the form on a page that posts to <paramref name="action"/>.</summary>
    private static (string, string)[] Fields(string html, string action)
    {
        var form = Regex.Match(html, "<form[^>]*action=\"" + Regex.Escape(action) + "\"[^>]*>(.*?)</form>", RegexOptions.Singleline);
        Assert.True(form.Success, "no button to " + action);
        return [.. Regex.Matches(form.Groups[1].Value, "<input type=\"hidden\" name=\"([^\"]+)\" value=\"([^\"]*)\"").Select(m => (m.Groups[1].Value, WebUtility.HtmlDecode(m.Groups[2].Value)))];
    }

    [Fact]
    public async Task An_answer_given_elsewhere_takes_the_buttons_of_the_notification()
    {
        await using var a = await AccessHost.StartAsync();
        await AskAsync(a, await a.Host.SessionOfAsync(OldInstall.GuestId));
        await AnnounceAsync(a);
        Assert.Equal(1, await ButtonsAsync(a));
        Assert.Equal(HttpStatusCode.SeeOther, (await a.OwnerPostAsync($"/centre/apps/{AccessHost.SecondId}/requests/{OldInstall.GuestId}/refuse")).Status);
        Assert.Equal(0, await ButtonsAsync(a));
    }

    [Fact]
    public async Task The_history_of_a_person_is_the_owners_and_has_a_way_back()
    {
        await using var a = await AccessHost.StartAsync();
        await a.OwnerPostAsync(Person(OldInstall.MemberId), Switch(AccessHost.SecondId, "viewer", true));
        var page = await a.GetAsync(Person(OldInstall.MemberId) + "/history", a.Owner);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("href=\"" + Person(OldInstall.MemberId) + "\"", page.Html);
    }

    [Fact]
    public async Task The_invitation_gives_only_the_ticked_apps()
    {
        await using var a = await AccessHost.StartAsync();
        var made = await a.OwnerPostAsync("/persons/invite", ("name", "newbie"), (AccessHost.Field(AccessHost.SecondId), "1"));
        await a.FinishInviteAsync(AccessHost.TokenOf(made));
        Assert.Equal(["Second App=viewer"], await a.RolesOfAsync("newbie"));
    }

    [Theory]
    [InlineData("/people", "/persons")]
    [InlineData("/people/new", "/persons/invite")]
    [InlineData("/invite", "/persons/invite")]
    [InlineData("/people/6f9619ff-8b86-d011-b42d-00c04fc964ff", "/persons/6f9619ff-8b86-d011-b42d-00c04fc964ff")]
    [InlineData("/people/6f9619ff-8b86-d011-b42d-00c04fc964ff/block", null)]
    [InlineData("/invite/some-token", null)]
    [InlineData("/persons", null)]
    public void The_old_addresses_lead_to_the_people_app_and_nothing_else(string path, string? to) => Assert.Equal(to, PeopleRedirects.To(path));

    [Theory]
    [InlineData("192.168.1.4", "persons.place.home")]
    [InlineData("10.0.0.1", "persons.place.home")]
    [InlineData("172.20.0.9", "persons.place.home")]
    [InlineData("fd00::1", "persons.place.home")]
    [InlineData("::ffff:127.0.0.1", "persons.place.home")]
    [InlineData("192.0.2.7", "persons.place.away")]
    [InlineData("2001:db8::1", "persons.place.away")]
    [InlineData("", null)]
    [InlineData("nonsense", null)]
    public void A_device_is_at_home_or_away_by_its_address_alone(string address, string? key) => Assert.Equal(key, DevicePlace.Key(address));
}
