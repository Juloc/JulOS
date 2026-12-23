using System.Net;
using Base.Accounts;
using Base.Data;
using JulOS.Access;
using JulOS.Tests.Import;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Access;

/// <summary>
/// Steps 3d and 3e (decisions 28 and 29): the invitation to one or more apps, and the registration of a person who comes in by themselves, with the four modes SET PER APP. The owner's decisions of 7 December 2026: accounts live at JulOS, a person has a role only in the apps
/// they were let into, only the pinned owner is admin everywhere.
/// </summary>
public class AccessTests
{
    private static string First => OldInstall.AppClientId;

    // ---- the invitation ----

    [Fact]
    public async Task An_invited_person_gets_exactly_the_roles_the_owner_chose_and_can_sign_in_to_those_apps_only()
    {
        await using var a = await AccessHost.StartAsync();
        // a third app the person is not invited to
        await a.Host.Data.ExecAsync("insert into oidc_apps (name, client_id, secret_hash, redirect_uris, roles) values ('Third App', 'bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb', 'seed-filler-hash', array['https://third.example.com/cb'], array['member'])", CancellationToken.None);

        var made = await a.OwnerPostAsync("/persons/invite", ("name", "newbie"), (AccessHost.Field(OldInstall.AppId), "editor"), (AccessHost.Field(AccessHost.SecondId), "viewer"));
        var token = AccessHost.TokenOf(made);
        Assert.Contains("no-store", made.Cache);                                      // the link is shown once and no cache keeps it
        Assert.Equal("invited", await a.StateOfAsync("newbie"));
        Assert.Equal(2, await a.Host.CountAsync("select count(*) from app_invites"));
        Assert.Empty(await a.RolesOfAsync("newbie"));                                  // nothing is given before the person has finished the invitation
        Assert.Equal(1, await a.Host.CountAsync("select count(*) from account_audit where event = 'access.invite'"));

        var session = await a.FinishInviteAsync(token);
        Assert.Equal(["Second App=viewer", "Test App=editor"], await a.RolesOfAsync("newbie"));
        Assert.Equal(0, await a.Host.CountAsync("select count(*) from app_invites"));
        Assert.Equal("active", await a.StateOfAsync("newbie"));

        Assert.StartsWith(OldInstall.AppReturn + "?code=", await a.ToFirstAppAsync(session));
        Assert.StartsWith(AccessHost.SecondReturn + "?code=", await a.ToSecondAppAsync(session));
        Assert.StartsWith("/oidc/no-access", await a.AuthorizeAsync(session, "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb", "https://third.example.com/cb"));
        Assert.Equal(2, await a.Host.CountAsync("select count(*) from account_audit where event = 'access.joined'"));
    }

    [Fact]
    public async Task An_invitation_whose_role_the_app_dropped_meanwhile_is_refused_and_makes_nobody_and_a_half_gone_one_gives_the_rest()
    {
        await using var a = await AccessHost.StartAsync();
        var made = await a.OwnerPostAsync("/persons/invite", ("name", "late"), (AccessHost.Field(AccessHost.SecondId), "viewer"));
        var token = AccessHost.TokenOf(made);
        await a.Host.Data.ExecAsync("update oidc_apps set roles = array['admin', 'member'] where id = $1", CancellationToken.None, AccessHost.SecondId);          // the owner dropped 'viewer'

        var first = await a.PostAsync("/invite/" + token, null, null, ("password", AccessHost.Password));
        var secret = System.Text.RegularExpressions.Regex.Match(first.Html, """<code class="secret grow">([^<]*)</code>""").Groups[1].Value.Replace(" ", "");
        var code = Totp.Hotp(Base32.Decode(secret), a.Host.Clock.GetUtcNow().ToUnixTimeSeconds() / Totp.StepSeconds);
        var done = await a.PostAsync("/invite/" + token, null, null, ("step", "2"), ("saved", "1"), ("totp", code));
        Assert.NotEqual(HttpStatusCode.SeeOther, done.Status);
        Assert.Contains("out of date", done.Html);
        Assert.Equal("invited", await a.StateOfAsync("late"));                      // nobody is made without a place: the step is undone
        Assert.Empty(await a.RolesOfAsync("late"));
        Assert.Equal(1, await a.Host.CountAsync("select count(*) from app_invites"));

        // two apps, one role gone: the other is given and the history keeps a line for the gone one
        var both = AccessHost.TokenOf(await a.OwnerPostAsync("/persons/invite", ("name", "half"), (AccessHost.Field(OldInstall.AppId), "editor"), (AccessHost.Field(AccessHost.SecondId), "member")));
        await a.Host.Data.ExecAsync("update oidc_apps set roles = array['admin'] where id = $1", CancellationToken.None, AccessHost.SecondId);
        await a.FinishInviteAsync(both);
        Assert.Equal(["Test App=editor"], await a.RolesOfAsync("half"));
        Assert.Equal(1, await a.Host.CountAsync("select count(*) from account_audit where event = 'access.invite_outdated' and user_name = 'half' and detail = 'Second App = member'"));
    }

    [Fact]
    public async Task The_invitation_of_the_owner_asks_Really_names_every_wrong_field_and_makes_nobody_without_the_press()
    {
        await using var a = await AccessHost.StartAsync();
        var noPress = await a.PostAsync("/persons/invite", a.Owner, null, ("name", "nobody"), (AccessHost.Field(OldInstall.AppId), "editor"));
        Assert.True(ReallyKit.IsReally(noPress.Status, noPress.Html));
        Assert.Null(await a.StateOfAsync("nobody"));

        // no app chosen, a role the app does not offer, the admin of another, a name that is no name: each stands at once and nothing is written
        var none = await a.OwnerPostAsync("/persons/invite", ("name", "nobody"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, none.Status);
        Assert.Contains("Switch on at least one app.", none.Html);
        var wrong = await a.OwnerPostAsync("/persons/invite", ("name", "nobody"), (AccessHost.Field(OldInstall.AppId), "emperor"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrong.Status);
        Assert.Contains("is not yours to give", wrong.Html);
        var bad = await a.OwnerPostAsync("/persons/invite", ("name", "NO NAME!"), (AccessHost.Field(OldInstall.AppId), "editor"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.Status);
        Assert.Null(await a.StateOfAsync("nobody"));
        Assert.Equal(0, await a.Host.CountAsync("select count(*) from app_invites"));
    }

    [Fact]
    public async Task An_invitation_that_cannot_be_recorded_leaves_no_person_and_no_link()
    {
        await using var a = await AccessHost.StartAsync();
        await a.Host.Data.ExecAsync("drop table app_invites", CancellationToken.None);
        var made = await a.OwnerPostAsync("/persons/invite", ("name", "ghost"), (AccessHost.Field(OldInstall.AppId), "editor"));
        Assert.Equal(HttpStatusCode.InternalServerError, made.Status);
        Assert.Null(await a.StateOfAsync("ghost"));
        Assert.Equal(0, await a.Host.CountAsync("select count(*) from invites"));
    }

    [Fact]
    public async Task A_person_who_may_invite_nobody_finds_no_page_and_a_post_makes_nobody()
    {
        await using var a = await AccessHost.StartAsync();
        var member = await a.GetAsync("/persons/invite", a.Member);                       // mode 1 everywhere: only the owner invites
        Assert.Equal(HttpStatusCode.NotFound, member.Status);
        var post = await a.PostAsync("/persons/invite", a.Member, null, ("name", "sneaky"), (AccessHost.Field(OldInstall.AppId), "editor"));
        Assert.Equal(HttpStatusCode.NotFound, post.Status);
        Assert.Null(await a.StateOfAsync("sneaky"));
        Assert.Equal(HttpStatusCode.OK, (await a.GetAsync("/persons/invite", a.Owner)).Status);
    }

    // ---- mode 1 and the leak between apps ----

    [Fact]
    public async Task Mode_one_is_the_default_and_refuses_registration_for_that_app_also_while_another_app_is_open()
    {
        await using var a = await AccessHost.StartAsync();
        var policy = a.Host.Kit.App.Services.GetRequiredService<RegistrationPolicy>();
        Assert.Equal(RegistrationMode.Invite, policy.Mode);
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync("/register?for=" + First, null)).Status);          // no app lets a stranger in: there is no page
        Assert.Equal("invite", await a.Host.Data.ScalarAsync<string>("select registration from oidc_apps where id = $1", CancellationToken.None, OldInstall.AppId));

        await a.SetModeAsync(AccessHost.SecondId, "open");                      // the second app opens: the base opens its page, the hook says no for the first
        Assert.Equal(RegistrationMode.Open, policy.Mode);
        var refused = await a.RegisterAsync("stranger1", First);
        Assert.NotEqual(HttpStatusCode.OK, refused.Status);
        Assert.NotEqual(HttpStatusCode.SeeOther, refused.Status);
        var noApp = await a.RegisterAsync("stranger2", null);
        Assert.NotEqual(HttpStatusCode.SeeOther, noApp.Status);
        var unknown = await a.RegisterAsync("stranger3", "cccccccccccccccccccccccccccccccc");
        Assert.NotEqual(HttpStatusCode.SeeOther, unknown.Status);
        Assert.Equal(0, await a.Host.CountAsync("select count(*) from users where name like 'stranger%'"));
        Assert.Equal(0, await a.Host.CountAsync("select count(*) from oidc_roles where user_id not in ($1, $2, $3, $4)", OldInstall.OwnerId, OldInstall.MemberId, OldInstall.GuestId, OldInstall.PendingId));
    }

    // ---- mode 2 ----

    [Fact]
    public async Task In_mode_two_a_member_invites_only_to_that_app_and_only_with_its_default_role()
    {
        await using var a = await AccessHost.StartAsync();
        await a.SetModeAsync(OldInstall.AppId, "members");
        var policy = a.Host.Kit.App.Services.GetRequiredService<RegistrationPolicy>();
        Assert.Equal(RegistrationMode.Members, policy.Mode);

        var page = await a.GetAsync("/persons/invite", a.Member);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains("Test App", page.Html);
        Assert.DoesNotContain("Second App", page.Html);                          // an app the member has no role in is not offered
        Assert.DoesNotContain("value=\"user\"", page.Html);                      // only the default role: the last of the list, editor

        // an app the member may not offer (the form has no field for it: nothing is chosen) and the other role of this app: refused, nobody is made
        foreach (var fields in new[]
        {
            new[] { (AccessHost.Field(AccessHost.SecondId), "viewer") },
            new[] { (AccessHost.Field(OldInstall.AppId), "user") },
        })
        {
            var refused = await a.PostAsync("/persons/invite", a.Member, null, [("name", "guestof"), .. fields]);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, refused.Status);
            Assert.Null(await a.StateOfAsync("guestof"));
        }

        var made = await a.PostAsync("/persons/invite", a.Member, null, ("name", "guestof"), (AccessHost.Field(OldInstall.AppId), "editor"));
        var session = await a.FinishInviteAsync(AccessHost.TokenOf(made));
        Assert.Equal(["Test App=editor"], await a.RolesOfAsync("guestof"));
        Assert.StartsWith(OldInstall.AppReturn + "?code=", await a.ToFirstAppAsync(session));
        Assert.StartsWith("/oidc/no-access", await a.ToSecondAppAsync(session));
        Assert.Equal("test-member", await a.Host.Data.ScalarAsync<string>("select created_by from invites i join users u on u.id = i.user_id where u.name = 'guestof'", CancellationToken.None));

        // five open invitations at a time (the one made first is finished), as in the base
        for (var i = 0; i < 5; i++) AccessHost.TokenOf(await a.PostAsync("/persons/invite", a.Member, null, ("name", "more" + i), (AccessHost.Field(OldInstall.AppId), "editor")));
        Assert.Equal(HttpStatusCode.TooManyRequests, (await a.PostAsync("/persons/invite", a.Member, null, ("name", "toomany"), (AccessHost.Field(OldInstall.AppId), "editor"))).Status);

        // the person who has no role in an app of mode two or more may invite nobody
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync("/persons/invite", await a.Host.SessionOfAsync(OldInstall.GuestId))).Status);
    }

    [Fact]
    public async Task The_invitation_of_the_base_by_a_member_cannot_make_a_person_without_an_app()
    {
        await using var a = await AccessHost.StartAsync();
        await a.SetModeAsync(OldInstall.AppId, "members");                        // the base now lets members invite at /people/invite, with no app named
        var made = await a.PostAsync("/people/invite", a.Member, null, ("name", "noapp"));
        var token = AccessHost.TokenOf(made);
        var first = await a.PostAsync("/invite/" + token, null, null, ("password", AccessHost.Password));
        Assert.Equal(HttpStatusCode.OK, first.Status);
        var secret = System.Text.RegularExpressions.Regex.Match(first.Html, """<code class="secret grow">([^<]*)</code>""").Groups[1].Value.Replace(" ", "");
        var code = Totp.Hotp(Base32.Decode(secret), a.Host.Clock.GetUtcNow().ToUnixTimeSeconds() / Totp.StepSeconds);
        var done = await a.PostAsync("/invite/" + token, null, null, ("step", "2"), ("saved", "1"), ("totp", code));
        Assert.NotEqual(HttpStatusCode.SeeOther, done.Status);
        Assert.Contains("not for an app", done.Html);
        Assert.Equal("invited", await a.StateOfAsync("noapp"));                  // the step is undone with the hook's refusal
        Assert.Empty(await a.RolesOfAsync("noapp"));
    }

    // ---- mode 3 ----

    [Fact]
    public async Task In_mode_three_a_stranger_waits_without_a_role_and_the_owner_lets_them_in_with_a_role_or_turns_them_away()
    {
        await using var a = await AccessHost.StartAsync();
        await a.SetModeAsync(AccessHost.SecondId, "approval");

        var asked = await a.RegisterAsync("hopeful", AccessHost.SecondClient);
        Assert.Equal(HttpStatusCode.SeeOther, asked.Status);
        var session = asked.Session!;
        Assert.Equal(1, await a.Host.CountAsync("select count(*) from app_requests"));
        Assert.Empty(await a.RolesOfAsync("hopeful"));
        Assert.StartsWith("/oidc/no-access", await a.ToSecondAppAsync(session));            // waiting is no access
        Assert.Equal(HttpStatusCode.Forbidden, (await a.GetAsync("/centre", session)).Status);

        // the owner is told once, with a link to the page of the request (night 13 Dec: "My apps" is gone)
        var sp = a.Host.Kit.App.Services;
        var worker = new RequestNoticeWorker(sp.GetRequiredService<Microsoft.Extensions.DependencyInjection.IServiceScopeFactory>(), sp.GetRequiredService<ReadRequestNotices>(), sp.GetRequiredService<MarkRequestAnnounced>(), sp.GetRequiredService<Base.Web.Notifications.Notifier>(), sp.GetRequiredService<Base.Ui.TextCatalog>(), Microsoft.Extensions.Logging.Abstractions.NullLogger<RequestNoticeWorker>.Instance);
        await worker.RoundAsync(CancellationToken.None);
        await worker.RoundAsync(CancellationToken.None);
        Assert.Equal(1, await a.Host.CountAsync($"select count(*) from notifications where kind = 'access' and user_id = '{OldInstall.OwnerId}' and link = '/persons' and body like '%hopeful%'"));

        // the owner sees the request on the page of the app and answers it
        var id = await a.Host.Data.ScalarAsync<Guid>("select id from users where name = 'hopeful'", CancellationToken.None);
        Assert.Contains("hopeful", (await a.GetAsync($"/centre/apps/{AccessHost.SecondId}", a.Owner)).Html);
        var noPress = await a.PostAsync($"/centre/apps/{AccessHost.SecondId}/requests/{id}", a.Owner, null, ("role", "member"));
        Assert.True(ReallyKit.IsReally(noPress.Status, noPress.Html));
        Assert.Empty(await a.RolesOfAsync("hopeful"));
        var wrongRole = await a.OwnerPostAsync($"/centre/apps/{AccessHost.SecondId}/requests/{id}", ("role", "emperor"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, wrongRole.Status);
        var approved = await a.OwnerPostAsync($"/centre/apps/{AccessHost.SecondId}/requests/{id}", ("role", "member"));
        Assert.Equal(HttpStatusCode.SeeOther, approved.Status);
        Assert.Equal(["Second App=member"], await a.RolesOfAsync("hopeful"));
        Assert.Equal(0, await a.Host.CountAsync("select count(*) from app_requests"));
        Assert.StartsWith(AccessHost.SecondReturn + "?code=", await a.ToSecondAppAsync(session));
        Assert.Equal(1, await a.Host.CountAsync("select count(*) from account_audit where event = 'access.approved'"));

        // a second one is turned away: nothing, and the request is gone (the account stays)
        var second = await a.RegisterAsync("unlucky", AccessHost.SecondClient);
        var secondId = await a.Host.Data.ScalarAsync<Guid>("select id from users where name = 'unlucky'", CancellationToken.None);
        var refused = await a.OwnerPostAsync($"/centre/apps/{AccessHost.SecondId}/requests/{secondId}/refuse");
        Assert.Equal(HttpStatusCode.SeeOther, refused.Status);
        Assert.Empty(await a.RolesOfAsync("unlucky"));
        Assert.Equal(0, await a.Host.CountAsync("select count(*) from app_requests"));
        Assert.StartsWith("/oidc/no-access", await a.ToSecondAppAsync(second.Session!));
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync($"/centre/apps/{AccessHost.SecondId}/requests/{secondId}", a.Owner)).Status);      // answered: gone
    }

    [Fact]
    public async Task A_role_given_on_the_role_page_ends_the_waiting_request_and_a_later_approval_finds_nothing_to_overwrite()
    {
        await using var a = await AccessHost.StartAsync();
        await a.SetModeAsync(AccessHost.SecondId, "approval");
        var guest = await a.Host.SessionOfAsync(OldInstall.GuestId);
        Assert.Equal(HttpStatusCode.OK, (await a.PostAsync(NoAccess(AccessHost.SecondClient), guest, null)).Status);
        Assert.Equal(1, await a.Host.CountAsync("select count(*) from app_requests"));

        var given = await a.OwnerPostAsync($"/centre/apps/{AccessHost.SecondId}/roles/{OldInstall.GuestId}", ("role", "viewer"));
        Assert.Equal(HttpStatusCode.SeeOther, given.Status);
        Assert.Contains("Second App=viewer", await a.RolesOfAsync("test-guest"));
        Assert.Equal(0, await a.Host.CountAsync("select count(*) from app_requests"));          // answered with the role

        // the request page of the old request is gone, and nothing overwrites the role
        Assert.Equal(HttpStatusCode.NotFound, (await a.GetAsync($"/centre/apps/{AccessHost.SecondId}/requests/{OldInstall.GuestId}", a.Owner)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await a.OwnerPostAsync($"/centre/apps/{AccessHost.SecondId}/requests/{OldInstall.GuestId}", ("role", "member"))).Status);          // the post is the page of a gone request: 404, also before the "Really?" (the base shows the question only over a page that loads)
        Assert.Contains("Second App=viewer", await a.RolesOfAsync("test-guest"));
    }

    [Fact]
    public async Task Nobody_but_the_owner_answers_a_request()
    {
        await using var a = await AccessHost.StartAsync();
        await a.SetModeAsync(AccessHost.SecondId, "approval");
        await a.RegisterAsync("hopeful", AccessHost.SecondClient);
        var id = await a.Host.Data.ScalarAsync<Guid>("select id from users where name = 'hopeful'", CancellationToken.None);
        var second = await a.Host.Kit.AddPersonAsync("second-admin", "admin");
        var other = await a.PostAsync($"/centre/apps/{AccessHost.SecondId}/requests/{id}", second.Token, second.Id, ("role", "member"));
        Assert.Equal(HttpStatusCode.Forbidden, other.Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await a.PostAsync($"/centre/apps/{AccessHost.SecondId}/requests/{id}", a.Member, OldInstall.MemberId, ("role", "member"))).Status);
        Assert.Empty(await a.RolesOfAsync("hopeful"));
        Assert.Equal(1, await a.Host.CountAsync("select count(*) from app_requests"));
    }

    // ---- mode 4 ----

    [Fact]
    public async Task In_mode_four_a_stranger_has_the_default_role_of_that_app_at_once_and_of_no_other()
    {
        await using var a = await AccessHost.StartAsync();
        await a.SetModeAsync(AccessHost.SecondId, "open");                         // no default chosen: the last role of the list that is not admin
        var done = await a.RegisterAsync("joiner", AccessHost.SecondClient);
        Assert.Equal(HttpStatusCode.SeeOther, done.Status);
        Assert.Equal(["Second App=viewer"], await a.RolesOfAsync("joiner"));
        Assert.StartsWith(AccessHost.SecondReturn + "?code=", await a.ToSecondAppAsync(done.Session!));
        Assert.StartsWith("/oidc/no-access", await a.ToFirstAppAsync(done.Session!));
        Assert.Equal(["member"], await a.Host.Data.QueryAsync("select unnest(roles) from users where name = 'joiner'", r => r.GetString(0), CancellationToken.None));          // an account at JulOS, a member, never an administrator

        // the owner chooses another default role: the next newcomer has it
        await a.SetModeAsync(AccessHost.SecondId, "open", "member");
        var next = await a.RegisterAsync("joiner2", AccessHost.SecondClient);
        Assert.Equal(["Second App=member"], await a.RolesOfAsync("joiner2"));
        Assert.Equal(1, await a.Host.CountAsync("select count(*) from account_audit where event = 'access.registered' and user_name = 'joiner2'"));

        // admin is never a default role, and an app that offers nothing else cannot be opened
        var admin = await a.OwnerPostAsync($"/centre/apps/{AccessHost.SecondId}/registration", ("mode", "open"), ("default_role", "admin"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, admin.Status);
        await a.Host.Data.ExecAsync("update oidc_apps set roles = array['admin'] where id = $1", CancellationToken.None, AccessHost.SecondId);
        var only = await a.OwnerPostAsync($"/centre/apps/{AccessHost.SecondId}/registration", ("mode", "open"), ("default_role", ""));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, only.Status);
        Assert.NotEqual(HttpStatusCode.SeeOther, (await a.RegisterAsync("joiner3", AccessHost.SecondClient)).Status);          // and one that was open but has nothing to give any more refuses
        Assert.Null(await a.StateOfAsync("joiner3"));
        Assert.NotNull(next.Session);
    }

    [Fact]
    public async Task A_blocked_app_takes_nobody_in_by_itself()
    {
        await using var a = await AccessHost.StartAsync();
        await a.SetModeAsync(AccessHost.SecondId, "open");
        await a.OwnerPostAsync($"/centre/apps/{AccessHost.SecondId}/block");
        Assert.NotEqual(HttpStatusCode.SeeOther, (await a.RegisterAsync("late", AccessHost.SecondClient)).Status);
        Assert.Null(await a.StateOfAsync("late"));
    }

    [Fact]
    public async Task A_failure_of_the_hook_rolls_the_account_back_with_everything_it_wrote()
    {
        await using var a = await AccessHost.StartAsync();
        await a.SetModeAsync(AccessHost.SecondId, "approval");
        await a.Host.Data.ExecAsync("drop table app_requests", CancellationToken.None);          // the hook cannot write its row: it throws
        var done = await a.RegisterAsync("doomed", AccessHost.SecondClient);
        Assert.Equal(HttpStatusCode.InternalServerError, done.Status);
        Assert.Equal("registering", await a.StateOfAsync("doomed"));                              // the step that confirms the person was undone with the hook's failure
        Assert.Empty(await a.RolesOfAsync("doomed"));
        Assert.Equal(0, await a.Host.CountAsync("select count(*) from account_audit where event = 'register.done' and user_name = 'doomed'"));
    }

    // ---- asking, as a person who has an account already (HA-02) ----

    private static string NoAccess(string client) => $"/oidc/no-access?client_id={client}";

    [Fact]
    public async Task A_person_without_a_role_asks_for_access_on_the_page_no_access_once_and_the_page_says_it_waits()
    {
        await using var a = await AccessHost.StartAsync();
        await a.SetModeAsync(AccessHost.SecondId, "approval");
        var guest = await a.Host.SessionOfAsync(OldInstall.GuestId);

        var before = await a.GetAsync(NoAccess(AccessHost.SecondClient), guest);
        Assert.Equal(HttpStatusCode.Forbidden, before.Status);
        Assert.Contains("Ask for access", before.Html);

        var asked = await a.PostAsync(NoAccess(AccessHost.SecondClient), guest, null);
        Assert.Equal(HttpStatusCode.OK, asked.Status);
        Assert.Contains("Request sent, you will be told.", asked.Html);
        Assert.DoesNotContain("Ask for access", asked.Html);
        Assert.Equal(1, await a.Host.CountAsync($"select count(*) from app_requests where user_id = '{OldInstall.GuestId}' and app_id = '{AccessHost.SecondId}' and not notified"));
        Assert.Equal(1, await a.Host.CountAsync("select count(*) from account_audit where event = 'access.requested' and user_name = 'test-guest'"));
        Assert.DoesNotContain(await a.RolesOfAsync("test-guest"), r => r.StartsWith("Second App", StringComparison.Ordinal));

        var after = await a.GetAsync(NoAccess(AccessHost.SecondClient), guest);
        Assert.Contains("Request sent, you will be told.", after.Html);
        Assert.DoesNotContain("Ask for access", after.Html);

        // a second ask makes no second request; the owner sees the one on the page of the app
        Assert.Equal(HttpStatusCode.Conflict, (await a.PostAsync(NoAccess(AccessHost.SecondClient), guest, null)).Status);
        Assert.Equal(1, await a.Host.CountAsync("select count(*) from app_requests"));
        Assert.Contains("test-guest", (await a.GetAsync($"/centre/apps/{AccessHost.SecondId}", a.Owner)).Html);
    }

    [Fact]
    public async Task Asking_is_limited_per_person_and_hour()
    {
        await using var a = await AccessHost.StartAsync();
        await a.SetModeAsync(AccessHost.SecondId, "approval");
        var guest = await a.Host.SessionOfAsync(OldInstall.GuestId);
        for (var i = 0; i < AskRules.PerHour; i++) await a.PostAsync(NoAccess(AccessHost.SecondClient), guest, null);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await a.PostAsync(NoAccess(AccessHost.SecondClient), guest, null)).Status);
        Assert.Equal(1, await a.Host.CountAsync("select count(*) from app_requests"));
        a.Host.Clock.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(HttpStatusCode.Conflict, (await a.PostAsync(NoAccess(AccessHost.SecondClient), await a.Host.SessionOfAsync(OldInstall.GuestId), null)).Status);          // asked again: waiting, no limit any more
    }

    [Fact]
    public async Task A_request_that_was_turned_away_may_be_made_again_only_after_24_hours()
    {
        await using var a = await AccessHost.StartAsync();
        await a.SetModeAsync(AccessHost.SecondId, "approval");
        var guest = await a.Host.SessionOfAsync(OldInstall.GuestId);
        Assert.Equal(HttpStatusCode.OK, (await a.PostAsync(NoAccess(AccessHost.SecondClient), guest, null)).Status);
        Assert.Equal(HttpStatusCode.SeeOther, (await a.OwnerPostAsync($"/centre/apps/{AccessHost.SecondId}/requests/{OldInstall.GuestId}/refuse")).Status);
        Assert.Equal(0, await a.Host.CountAsync("select count(*) from app_requests"));

        var soon = await a.GetAsync(NoAccess(AccessHost.SecondClient), guest);
        Assert.DoesNotContain("Ask for access", soon.Html);
        Assert.Contains("after 24 hours", soon.Html);
        Assert.Equal(HttpStatusCode.Conflict, (await a.PostAsync(NoAccess(AccessHost.SecondClient), guest, null)).Status);
        a.Host.Clock.Advance(TimeSpan.FromHours(23));
        Assert.Equal(HttpStatusCode.Conflict, (await a.PostAsync(NoAccess(AccessHost.SecondClient), await a.Host.SessionOfAsync(OldInstall.GuestId), null)).Status);
        Assert.Equal(0, await a.Host.CountAsync("select count(*) from app_requests"));

        a.Host.Clock.Advance(TimeSpan.FromHours(2));
        var later = await a.Host.SessionOfAsync(OldInstall.GuestId);
        Assert.Contains("Ask for access", (await a.GetAsync(NoAccess(AccessHost.SecondClient), later)).Html);
        Assert.Equal(HttpStatusCode.OK, (await a.PostAsync(NoAccess(AccessHost.SecondClient), later, null)).Status);
        Assert.Equal(1, await a.Host.CountAsync("select count(*) from app_requests"));
    }

    [Fact]
    public async Task In_mode_open_asking_gives_the_default_role_at_once()
    {
        await using var a = await AccessHost.StartAsync();
        await a.SetModeAsync(AccessHost.SecondId, "open", "member");
        var guest = await a.Host.SessionOfAsync(OldInstall.GuestId);
        var done = await a.PostAsync(NoAccess(AccessHost.SecondClient), guest, null);
        Assert.Equal(HttpStatusCode.OK, done.Status);
        Assert.Contains("You now have access", done.Html);
        Assert.Contains("Second App=member", await a.RolesOfAsync("test-guest"));
        Assert.Equal(0, await a.Host.CountAsync("select count(*) from app_requests"));
        Assert.Equal(1, await a.Host.CountAsync("select count(*) from account_audit where event = 'access.registered' and user_name = 'test-guest'"));
        Assert.StartsWith(AccessHost.SecondReturn + "?code=", await a.ToSecondAppAsync(guest));
    }

    [Fact]
    public async Task Asking_is_refused_for_a_closed_or_blocked_app_a_person_who_is_in_and_a_person_who_is_not_active()
    {
        await using var a = await AccessHost.StartAsync();
        var guest = await a.Host.SessionOfAsync(OldInstall.GuestId);

        // in modes one and two a signed-in person may ask too (the people app, 23 Dec): a request that waits, never a role
        foreach (var mode in new[] { "invite", "members" })
        {
            await a.SetModeAsync(AccessHost.SecondId, mode);
            Assert.Contains("Ask for access", (await a.GetAsync(NoAccess(AccessHost.SecondClient), guest)).Html);
            Assert.Equal(HttpStatusCode.OK, (await a.PostAsync(NoAccess(AccessHost.SecondClient), guest, null)).Status);
            Assert.Equal(1, await a.Host.CountAsync("select count(*) from app_requests"));
            Assert.DoesNotContain(await a.RolesOfAsync("test-guest"), r => r.StartsWith("Second App", StringComparison.Ordinal));
            await a.Host.Data.ExecAsync("delete from app_requests", CancellationToken.None);
            await a.Host.Data.ExecAsync("delete from account_audit where event = 'access.requested'", CancellationToken.None);
        }
        // a blocked app, an unknown one and a text that is no client id
        await a.SetModeAsync(AccessHost.SecondId, "open");
        await a.OwnerPostAsync($"/centre/apps/{AccessHost.SecondId}/block");
        Assert.Equal(HttpStatusCode.NotFound, (await a.PostAsync(NoAccess(AccessHost.SecondClient), guest, null)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await a.PostAsync(NoAccess("cccccccccccccccccccccccccccccccc"), guest, null)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await a.PostAsync(NoAccess("nonsense"), guest, null)).Status);

        // a person who has a role in the app asks for nothing (and gets no second role), the owner neither
        await a.SetModeAsync(OldInstall.AppId, "approval");
        Assert.Equal(HttpStatusCode.NotFound, (await a.PostAsync(NoAccess(First), a.Member, null)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await a.PostAsync(NoAccess(First), a.Owner, null)).Status);

        // a person who is not active asks for nothing (their session may still be read as one)
        await a.Host.Data.ExecAsync("update users set state = 'blocked' where id = $1", CancellationToken.None, OldInstall.GuestId);
        Assert.NotEqual(HttpStatusCode.OK, (await a.PostAsync(NoAccess(First), guest, null)).Status);
        Assert.Equal(0, await a.Host.CountAsync("select count(*) from app_requests"));
        Assert.DoesNotContain(await a.RolesOfAsync("test-guest"), r => !r.StartsWith("Blocked App", StringComparison.Ordinal));          // what the made-up install gave them, nothing more
        Assert.Equal(0, await a.Host.CountAsync("select count(*) from account_audit where event in ('access.requested', 'access.registered')"));
    }

    // ---- the setting of the base follows the apps ----

    [Fact]
    public async Task The_setting_of_the_base_is_the_most_open_mode_of_the_apps_and_is_derived_again_at_the_start_and_when_an_app_goes()
    {
        await using var a = await AccessHost.StartAsync();
        var policy = a.Host.Kit.App.Services.GetRequiredService<RegistrationPolicy>();
        async Task<string> Stored() => await a.Host.Data.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'people.registration'", CancellationToken.None) ?? "";

        await a.SetModeAsync(OldInstall.AppId, "members");
        Assert.Equal("members", await Stored());
        await a.SetModeAsync(AccessHost.SecondId, "approval");
        Assert.Equal("open", await Stored());                                     // never the base's own approval: the base cannot tell the apps apart
        Assert.Equal(RegistrationMode.Open, policy.Mode);
        await a.SetModeAsync(AccessHost.SecondId, "invite");
        Assert.Equal("members", await Stored());

        // an administrator's own change on the installation page does not stay: it is derived again at the start
        await a.Host.Data.ExecAsync("update instance_settings set value = to_jsonb('invite'::text) where key = 'people.registration'", CancellationToken.None);
        await a.Host.Kit.App.Services.GetRequiredService<AccessStore>().ApplyAsync(policy, CancellationToken.None);
        Assert.Equal("members", await Stored());
        Assert.Equal(RegistrationMode.Members, policy.Mode);

        // the app that opened the door goes: the door closes with it
        await a.SetModeAsync(AccessHost.SecondId, "open");
        Assert.Equal("open", await Stored());
        var deleted = await a.OwnerPostAsync($"/centre/apps/{AccessHost.SecondId}/delete");
        Assert.Equal(HttpStatusCode.SeeOther, deleted.Status);
        Assert.Equal("members", await Stored());
        Assert.Equal(RegistrationMode.Members, policy.Mode);
    }

    [Fact]
    public async Task The_mode_of_an_app_is_the_owners_alone_and_asks_Really()
    {
        await using var a = await AccessHost.StartAsync();
        var path = $"/centre/apps/{AccessHost.SecondId}/registration";
        Assert.Equal(HttpStatusCode.Forbidden, (await a.GetAsync(path, a.Member)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await a.PostAsync(path, a.Member, OldInstall.MemberId, ("mode", "open"))).Status);
        var second = await a.Host.Kit.AddPersonAsync("second-admin", "admin");
        Assert.Equal(HttpStatusCode.Forbidden, (await a.PostAsync(path, second.Token, second.Id, ("mode", "open"))).Status);
        var noPress = await a.PostAsync(path, a.Owner, null, ("mode", "open"));
        Assert.True(ReallyKit.IsReally(noPress.Status, noPress.Html));
        var bad = await a.OwnerPostAsync(path, ("mode", "everybody"), ("default_role", ""));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.Status);
        Assert.Equal("invite", await a.Host.Data.ScalarAsync<string>("select registration from oidc_apps where id = $1", CancellationToken.None, AccessHost.SecondId));
        Assert.Equal(0, await a.Host.CountAsync("select count(*) from account_audit where event = 'access.mode'"));
    }

    // ---- who sees what ----

    [Fact]
    public async Task A_person_sees_only_the_apps_they_have_a_role_in_and_the_centre_is_shown_to_the_owner_alone()
    {
        await using var a = await AccessHost.StartAsync();
        // "My apps" is gone (night 13 Dec): the desk lists the apps a person has a role in, also without script (base decision 505)
        var member = await a.GetAsync("/", a.Member);
        Assert.Contains("Test App", member.Html);
        Assert.DoesNotContain("Second App", member.Html);
        Assert.DoesNotContain("Blocked App", member.Html);
        var owner = await a.GetAsync("/", a.Owner);
        Assert.Contains("Test App", owner.Html);
        // "Second App" has no address, so the desk has no tile for it (DeskMemory: only apps that open)
        Assert.DoesNotContain("Blocked App", owner.Html);

        var second = await a.Host.Kit.AddPersonAsync("second-admin", "admin");
        Assert.Contains("href=\"/centre\"", owner.Html);
        var other = await a.GetAsync("/", second.Token);
        Assert.DoesNotContain("href=\"/centre\"", other.Html);                    // another administrator holds the permission but not the place
        Assert.Equal(HttpStatusCode.Forbidden, (await a.GetAsync("/centre", second.Token)).Status);           // and the page still says no by itself
        Assert.DoesNotContain("Test App", other.Html);                               // no role in any app, no app on the desk
    }

    [Fact]
    public async Task The_walkthrough_seed_of_the_app_applies_to_a_made_up_install()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        await kit.AddPersonAsync("seed-admin", "admin");
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "scripts", "walkthrough-seed.sql"))) dir = dir.Parent;
        Assert.NotNull(dir);
        await using var cmd = kit.Data.CreateCommand(await File.ReadAllTextAsync(Path.Combine(dir.FullName, "scripts", "walkthrough-seed.sql")));
        await cmd.ExecuteNonQueryAsync();
        Assert.Equal(1, await kit.Data.ScalarAsync<long>("select count(*) from app_requests", CancellationToken.None));
    }

    // ---- the rules, pure ----

    [Fact]
    public void The_default_role_is_the_owners_choice_or_the_last_role_that_is_not_admin_and_never_admin()
    {
        Assert.Equal("viewer", RegistrationModes.DefaultRole(["admin", "member", "viewer"], null));
        Assert.Equal("member", RegistrationModes.DefaultRole(["admin", "member", "viewer"], "member"));
        Assert.Equal("viewer", RegistrationModes.DefaultRole(["admin", "member", "viewer"], "emperor"));          // a role the app no longer offers
        Assert.Equal("viewer", RegistrationModes.DefaultRole(["admin", "member", "viewer"], "admin"));
        Assert.Equal("member", RegistrationModes.DefaultRole(["viewer", "admin", "member"], null));
        Assert.Null(RegistrationModes.DefaultRole(["admin"], null));
        Assert.Null(RegistrationModes.DefaultRole(["Admin"], "Admin"));
    }

    [Fact]
    public void The_setting_of_the_base_is_the_most_open_mode_and_never_the_bases_approval()
    {
        Assert.Equal("invite", RegistrationModes.InstanceWord([]));
        Assert.Equal("invite", RegistrationModes.InstanceWord(["invite", "invite"]));
        Assert.Equal("members", RegistrationModes.InstanceWord(["invite", "members"]));
        Assert.Equal("open", RegistrationModes.InstanceWord(["members", "approval"]));
        Assert.Equal("open", RegistrationModes.InstanceWord(["approval", "approval"]));
        Assert.Equal("open", RegistrationModes.InstanceWord(["open", "invite"]));
        Assert.Null(RegistrationModes.Clean("public"));
        Assert.Null(RegistrationModes.Clean("OPEN"));
        Assert.Equal("open", RegistrationModes.Clean("open"));
    }

    [Fact]
    public void Who_may_invite_to_which_app_with_which_role()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var c = Guid.NewGuid(); var d = Guid.NewGuid();
        ChoiceRow[] rows =
        [
            new(a, "A", ["admin", "member", "viewer"], "invite", null, true),
            new(b, "B", ["admin", "member", "viewer"], "members", null, true),
            new(c, "C", ["admin", "member", "viewer"], "open", "member", false),
            new(d, "D", ["admin"], "approval", null, true),
        ];
        var owner = AccessRules.Choices(true, rows);
        Assert.Equal(4, owner.Apps.Count);
        Assert.Equal(["admin", "member", "viewer"], owner.Apps[0].Roles);
        var person = AccessRules.Choices(false, rows);
        Assert.Equal([b], person.Apps.Select(x => x.AppId));                     // not A (mode one), not C (no role there), not D (nothing to give)
        Assert.Equal(["viewer"], person.Apps[0].Roles);
        Assert.True(AccessRules.Allowed(person, [(b, "viewer")]));
        Assert.False(AccessRules.Allowed(person, [(b, "member")]));
        Assert.False(AccessRules.Allowed(person, [(a, "viewer")]));
        Assert.False(AccessRules.Allowed(person, []));
        Assert.False(AccessRules.Allowed(owner, [(a, "member"), (a, "viewer")]));
    }
}
