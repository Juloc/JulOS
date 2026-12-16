using System.Net;
using Base.Data;
using Base.Service;
using JulOS.Hub;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.SignIn;

/// <summary>
/// The owner rule in the sign-in service (decisions 18, 122 and 131): the service pins the owner by the same setting as JulOS (<c>oidc.owner</c>, <c>IssuerOwner</c>), and an administrator who is not the owner never gives the role admin or touches the
/// owner or another administrator at <c>/people</c>; he keeps the rest of the page. The service has no centre and no app links, so it maps none of JulOS's strong steps. Nobody here is real (SEC-06).
/// </summary>
public class SignInOwnerRuleTests
{
    // ---- the rule, pure ----

    [Theory]
    [InlineData("/people/new", true, false)]
    [InlineData("/people/6f9619ff-8b86-d011-b42d-00c04fc964ff/role", true, true)]
    [InlineData("/people/6f9619ff-8b86-d011-b42d-00c04fc964ff/block", false, true)]
    [InlineData("/people/6f9619ff-8b86-d011-b42d-00c04fc964ff/unblock", false, true)]
    [InlineData("/people/6f9619ff-8b86-d011-b42d-00c04fc964ff/delete", false, true)]
    [InlineData("/people/6f9619ff-8b86-d011-b42d-00c04fc964ff/invite", false, true)]
    [InlineData("/people/6f9619ff-8b86-d011-b42d-00c04fc964ff/approve", false, true)]
    [InlineData("/people/6f9619ff-8b86-d011-b42d-00c04fc964ff/refuse", false, true)]
    public void The_steps_of_the_people_pages_that_the_rule_guards_are_named(string path, bool givesRole, bool onPerson)
    {
        var step = PeopleOwnerRule.StepOf(path);
        Assert.NotNull(step);
        Assert.Equal(givesRole, step.GivesRole);
        Assert.Equal(onPerson, step.Target is not null);
    }

    [Theory]
    [InlineData("/people")]
    [InlineData("/people/invite")]                 // a member's own invitation gives no role
    [InlineData("/people/6f9619ff-8b86-d011-b42d-00c04fc964ff")]
    [InlineData("/people/6f9619ff-8b86-d011-b42d-00c04fc964ff/history")]
    [InlineData("/account/password")]
    public void Other_paths_are_no_step(string path) => Assert.Null(PeopleOwnerRule.StepOf(path));

    [Fact]
    public void Only_the_owner_gives_admin_and_touches_an_owner_or_administrator()
    {
        var made = new PeopleStep(null, true);
        var role = new PeopleStep(Guid.NewGuid(), true);
        var block = new PeopleStep(Guid.NewGuid(), false);
        // the owner may do all of it
        Assert.False(PeopleOwnerRule.Refuses(made, "admin", actorIsOwner: true, targetIsPowerful: false));
        Assert.False(PeopleOwnerRule.Refuses(block, null, actorIsOwner: true, targetIsPowerful: true));
        // another administrator: not admin (in any spelling), not a person who is the owner or an administrator
        foreach (var admin in new[] { "admin", "Admin", " ADMIN " }) Assert.True(PeopleOwnerRule.Refuses(made, admin, actorIsOwner: false, targetIsPowerful: false));
        Assert.True(PeopleOwnerRule.Refuses(role, "admin", actorIsOwner: false, targetIsPowerful: false));
        Assert.True(PeopleOwnerRule.Refuses(role, "member", actorIsOwner: false, targetIsPowerful: true));
        Assert.True(PeopleOwnerRule.Refuses(block, null, actorIsOwner: false, targetIsPowerful: true));
        // and the rest stays his
        Assert.False(PeopleOwnerRule.Refuses(made, "member", actorIsOwner: false, targetIsPowerful: false));
        Assert.False(PeopleOwnerRule.Refuses(role, "viewer", actorIsOwner: false, targetIsPowerful: false));
        Assert.False(PeopleOwnerRule.Refuses(block, null, actorIsOwner: false, targetIsPowerful: false));
    }

    [Fact]
    public void The_owner_does_not_lower_block_or_delete_their_own_account_and_may_do_the_rest()
    {
        var role = new PeopleStep(Guid.NewGuid(), true, "role");
        var block = new PeopleStep(Guid.NewGuid(), false, "block");
        var delete = new PeopleStep(Guid.NewGuid(), false, "delete");
        var invite = new PeopleStep(Guid.NewGuid(), false, "invite");
        foreach (var lowered in new[] { "member", "viewer", "", null })
            Assert.True(PeopleOwnerRule.Refuses(role, lowered, actorIsOwner: true, targetIsPowerful: true, targetIsActor: true));
        Assert.True(PeopleOwnerRule.Refuses(block, null, actorIsOwner: true, targetIsPowerful: true, targetIsActor: true));
        Assert.True(PeopleOwnerRule.Refuses(delete, null, actorIsOwner: true, targetIsPowerful: true, targetIsActor: true));
        Assert.False(PeopleOwnerRule.Refuses(role, " Admin ", actorIsOwner: true, targetIsPowerful: true, targetIsActor: true));          // the same role again lowers nothing
        Assert.False(PeopleOwnerRule.Refuses(invite, null, actorIsOwner: true, targetIsPowerful: true, targetIsActor: true));
        // and on another person the owner is not held back
        Assert.False(PeopleOwnerRule.Refuses(role, "member", actorIsOwner: true, targetIsPowerful: true, targetIsActor: false));
        Assert.False(PeopleOwnerRule.Refuses(delete, null, actorIsOwner: true, targetIsPowerful: true, targetIsActor: false));
    }

    // ---- the service ----

    private sealed class World : IAsyncDisposable
    {
        public required AppKit Service;
        public required (Guid Id, string Token) Owner, Second, Member;

        public static async Task<World> CreateAsync()
        {
            var kit = await AppKit.StartAsync(background: false, signIn: true);
            // what the copy brings over: the owner is a person pinned in the setting, the same as in JulOS
            var owner = await kit.AddPersonAsync("the-owner", "admin");
            var second = await kit.AddPersonAsync("second-admin", "admin");
            var member = await kit.AddPersonAsync("plain-member", "member");
            await kit.Data.ExecAsync("insert into instance_settings (key, value) values ('oidc.owner', to_jsonb($1::text))", CancellationToken.None, owner.Id.ToString());
            return new World { Service = kit, Owner = owner, Second = second, Member = member };
        }

        public async ValueTask DisposeAsync() => await Service.DisposeAsync();

        public Task<HttpResponseMessage> GetAsync(string path, string token)
        {
            var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOS.SignIn.SignInHost.AppIdValue), https: false) + "=" + token);
            return Service.Client.SendAsync(request);
        }

        /// <summary>A post as the page's form sends it; a step that asks "Really?" gets its press (AUTH-15).</summary>
        public async Task<(HttpStatusCode Status, string Html)> PostAsync(string path, string token, params (string, string)[] fields)
        {
            var answer = await SendAsync(path, token, fields);
            if (!ReallyKit.IsReally(answer.Status, answer.Html)) return answer;
            var (action, question) = ReallyKit.Question(answer.Html);
            return await SendAsync(action, token, question);
        }

        private async Task<(HttpStatusCode Status, string Html)> SendAsync(string path, string token, (string, string)[] fields)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))) };
            request.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOS.SignIn.SignInHost.AppIdValue), https: false) + "=" + token);
            request.Headers.Add("Origin", "http://localhost");
            request.Headers.Add("X-Base", "1");
            request.Headers.Add("Accept-Language", "en");
            using var response = await Service.Client.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        public Task<string> RoleOfAsync(Guid id) => Service.Data.ScalarAsync<string>("select roles[1] from users where id = $1", CancellationToken.None, id)!;
        public Task<long> CountAsync(string sql) => Service.Data.ScalarAsync<long>(sql, CancellationToken.None);
    }

    [Fact]
    public async Task The_service_pins_the_owner_by_the_same_setting_as_JulOS_and_the_owner_is_the_pinned_person_not_the_oldest()
    {
        await using var w = await World.CreateAsync();
        Assert.Equal(w.Owner.Id, await w.Service.Data.ScalarAsync<Guid>($"select ({IssuerOwner.IdSql})", CancellationToken.None));
        // the pin holds when another administrator is older: move the pin to the second one
        await w.Service.Data.ExecAsync("update instance_settings set value = to_jsonb($1::text) where key = 'oidc.owner'", CancellationToken.None, w.Second.Id.ToString());
        Assert.Equal(w.Second.Id, await w.Service.Data.ScalarAsync<Guid>($"select ({IssuerOwner.IdSql})", CancellationToken.None));
        Assert.Equal("oidc.owner", IssuerOwner.Key);
        Assert.Contains(JulOS.SignIn.SignInHost.Options.Settings, r => r.Key == IssuerOwner.Key);          // the same rule of the setting as JulOS (OPS-03)
    }

    [Fact]
    public async Task An_administrator_who_is_not_the_owner_cannot_give_the_role_admin_at_a_new_person_or_a_role_change()
    {
        await using var w = await World.CreateAsync();
        var people = await w.CountAsync("select count(*) from users");

        var made = await w.PostAsync("/people/new", w.Second.Token, ("name", "intruder-one"), ("role", "admin"));
        Assert.Equal(HttpStatusCode.Forbidden, made.Status);
        var raised = await w.PostAsync($"/people/{w.Member.Id}/role", w.Second.Token, ("role", "admin"));
        Assert.Equal(HttpStatusCode.Forbidden, raised.Status);
        var twice = await w.PostAsync($"/people/{w.Member.Id}/role", w.Second.Token, ("role", "member"), ("role", "admin"));
        Assert.Equal(HttpStatusCode.Forbidden, twice.Status);

        Assert.Equal(people, await w.CountAsync("select count(*) from users"));
        Assert.Equal("member", await w.RoleOfAsync(w.Member.Id));
    }

    [Fact]
    public async Task An_administrator_who_is_not_the_owner_cannot_touch_the_owner_or_another_administrator()
    {
        await using var w = await World.CreateAsync();
        var third = await w.Service.AddPersonAsync("third-admin", "admin");
        foreach (var target in new[] { w.Owner.Id, third.Id })
        {
            foreach (var step in new[] { "block", "delete", "role", "invite" })
            {
                var answer = await w.PostAsync($"/people/{target}/{step}", w.Second.Token, ("role", "member"));
                Assert.True(answer.Status == HttpStatusCode.Forbidden, $"{step} on {target}: {(int)answer.Status}");
            }
        }
        Assert.Equal("admin", await w.RoleOfAsync(w.Owner.Id));
        Assert.Equal("admin", await w.RoleOfAsync(third.Id));
        Assert.Equal(1, await w.CountAsync($"select count(*) from users where id = '{w.Owner.Id}' and state = 'active'"));
        Assert.Equal(0, await w.CountAsync("select count(*) from users where state = 'blocked'"));
    }

    [Fact]
    public async Task The_same_administrator_still_adds_and_changes_members_and_the_owner_does_everything()
    {
        await using var w = await World.CreateAsync();

        var added = await w.PostAsync("/people/new", w.Second.Token, ("name", "new-member"), ("role", "member"));
        Assert.Equal(HttpStatusCode.OK, added.Status);
        Assert.Equal(1, await w.CountAsync("select count(*) from users where name = 'new-member'"));
        var changed = await w.PostAsync($"/people/{w.Member.Id}/role", w.Second.Token, ("role", "viewer"));
        Assert.NotEqual(HttpStatusCode.Forbidden, changed.Status);
        Assert.Equal("viewer", await w.RoleOfAsync(w.Member.Id));

        // the owner gives the role admin; the page is open to him as it always was
        var raised = await w.PostAsync($"/people/{w.Member.Id}/role", w.Owner.Token, ("role", "admin"));
        Assert.NotEqual(HttpStatusCode.Forbidden, raised.Status);
        Assert.Equal("admin", await w.RoleOfAsync(w.Member.Id));
        var made = await w.PostAsync("/people/new", w.Owner.Token, ("name", "second-owner-made"), ("role", "admin"));
        Assert.Equal(HttpStatusCode.OK, made.Status);
        Assert.Equal("admin", await w.Service.Data.ScalarAsync<string>("select roles[1] from users where name = 'second-owner-made'", CancellationToken.None));
    }

    [Fact]
    public async Task A_form_the_guard_cannot_read_is_refused_for_a_person_who_is_not_the_owner_and_a_get_is_never_touched()
    {
        await using var w = await World.CreateAsync();
        // a body that is no form, and one that is too big for the pages (4 kB): a non-owner is refused, nothing is guessed
        using var plain = new HttpRequestMessage(HttpMethod.Post, "/people/new") { Content = new StringContent("name=x&role=admin", System.Text.Encoding.UTF8, "text/plain") };
        plain.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOS.SignIn.SignInHost.AppIdValue), https: false) + "=" + w.Second.Token);
        using var refusedPlain = await w.Service.Client.SendAsync(plain);
        Assert.Equal(HttpStatusCode.Forbidden, refusedPlain.StatusCode);
        using var big = new HttpRequestMessage(HttpMethod.Post, "/people/new") { Content = new FormUrlEncodedContent([new("name", "x"), new("role", "member"), new("pad", new string('a', PeopleOwnerGuard.MaxForm))]) };
        big.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOS.SignIn.SignInHost.AppIdValue), https: false) + "=" + w.Second.Token);
        using var refusedBig = await w.Service.Client.SendAsync(big);
        Assert.Equal(HttpStatusCode.Forbidden, refusedBig.StatusCode);

        using var list = await w.GetAsync("/people", w.Second.Token);
        Assert.Equal(HttpStatusCode.OK, list.StatusCode);
        using var person = await w.GetAsync($"/people/{w.Owner.Id}", w.Second.Token);
        Assert.Equal(HttpStatusCode.OK, person.StatusCode);
        using var nobody = await w.Service.Client.PostAsync("/people/new", new FormUrlEncodedContent([new("name", "x"), new("role", "admin")]));
        Assert.NotEqual(HttpStatusCode.OK, nobody.StatusCode);          // not signed in: the page answers as it always did, nothing is made
        Assert.Equal(0, await w.CountAsync("select count(*) from users where name = 'x'"));
    }

    [Fact]
    public async Task The_service_maps_none_of_the_strong_steps_of_JulOS_no_centre_no_connect_and_no_app_links()
    {
        await using var w = await World.CreateAsync();
        var routes = w.Service.App.Services.GetServices<EndpointDataSource>().SelectMany(s => s.Endpoints).OfType<RouteEndpoint>().Select(e => e.RoutePattern.RawText ?? "").ToList();
        Assert.DoesNotContain(routes, r => r.StartsWith("/centre", StringComparison.Ordinal) || r.StartsWith("/connect", StringComparison.Ordinal) || r.StartsWith("/settings/connect", StringComparison.Ordinal)
            || r.StartsWith("/store", StringComparison.Ordinal) || r.StartsWith("/install", StringComparison.Ordinal));
        foreach (var path in new[] { "/centre", "/centre/owner", "/connect", "/settings/connected-apps", "/centre/install" })
        {
            using var answer = await w.GetAsync(path, w.Owner.Token);
            Assert.True(answer.StatusCode == HttpStatusCode.NotFound, $"{path} answered {(int)answer.StatusCode}");
        }
    }

    [Fact]
    public async Task The_owner_cannot_lower_block_or_delete_their_own_account_at_the_pages_and_the_pin_stays()
    {
        await using var w = await World.CreateAsync();
        var self = w.Owner.Id;

        var lowered = await w.PostAsync($"/people/{self}/role", w.Owner.Token, ("role", "member"));
        Assert.Equal(HttpStatusCode.Forbidden, lowered.Status);
        var twice = await w.PostAsync($"/people/{self}/role", w.Owner.Token, ("role", "admin"), ("role", "member"));
        Assert.Equal(HttpStatusCode.Forbidden, twice.Status);          // a role named twice: for the owner's own account the weaker one counts (the page's pick of the two is not guessed)
        var blocked = await w.PostAsync($"/people/{self}/block", w.Owner.Token);
        Assert.Equal(HttpStatusCode.Forbidden, blocked.Status);
        var deleted = await w.PostAsync($"/people/{self}/delete", w.Owner.Token);
        Assert.Equal(HttpStatusCode.Forbidden, deleted.Status);

        Assert.Equal("admin", await w.RoleOfAsync(self));
        Assert.Equal(1, await w.CountAsync($"select count(*) from users where id = '{self}' and state = 'active'"));
        Assert.Equal(self, await w.Service.Data.ScalarAsync<Guid>($"select ({IssuerOwner.IdSql})", CancellationToken.None));

        // the owner still handles everybody else's account as before: lowering another administrator is theirs to do
        var other = await w.PostAsync($"/people/{w.Second.Id}/role", w.Owner.Token, ("role", "member"));
        Assert.NotEqual(HttpStatusCode.Forbidden, other.Status);
        Assert.Equal("member", await w.RoleOfAsync(w.Second.Id));
    }
}
