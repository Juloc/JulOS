using System.Net;
using JulOS.Tests.Hub;
using JulOS.Tests.Import;
using JulOS.Tools;

namespace JulOS.Tests.Tools;

/// <summary>"Für diese Sitzung" (decision 121): the person's yes for ONE dangerous tool the list names (the terminal of the Docker app) in ONE chat of ONE client. What it signs, what it never covers, how it ends.</summary>
public class ToolSessionGrantTests
{
    private const string Chat = "chat-aaaa-0001", Terminal = "open_terminal", Args = "{\"stack\":\"web\",\"container\":\"app\"}";

    /// <summary>The door over the made-up install where the app is the docker app: the setting <c>store.dockerapp_origin</c> names the address of its link (its id at the AI app is whatever it is: here "todo"), the member's client at level propose.</summary>
    private static async Task<ToolsHost> DockerAsync(string? setting = ToolsHost.AppOrigin, string toolApp = ToolsHost.ToolApp)
    {
        var h = await ToolsHost.OverAsync(await IssuerHost.StartAsync(), OldInstall.AppId, ToolsHost.AppOrigin, toolApp);
        if (setting is not null) await h.Data.ExecAsync("insert into instance_settings (key, value) values ('store.dockerapp_origin', to_jsonb($1::text))", setting);
        await h.ClientAsync("propose");
        await h.Data.ExecAsync("update tool_clients set trusted = true where via_client = $1", ToolsHost.ClientA);          // a trusted client: the tests of the grant itself are not about outside text (see the test of that)
        return h;
    }

    private static async Task<(Guid Id, string Fingerprint)> AskAsync(ToolsHost h, string tool = Terminal, string arguments = Args, string? chat = Chat, string danger = "dangerous")
    {
        var id = ToolsHost.ProposalOf(await h.ProposeAsync(tool, arguments, danger, chat));
        return (id, await h.FingerprintOfAsync(id));
    }

    /// <summary>A terminal request from <see cref="Chat"/> and the person's choice "Für diese Sitzung" on its sheet.</summary>
    private static async Task<ToolsHost.Person> SessionAsync(ToolsHost h, string chat = Chat, string? arguments = null)
    {
        var (id, fingerprint) = await AskAsync(h, arguments: arguments ?? (chat == Chat ? Args : "{\"stack\":\"" + chat + "\"}"), chat: chat);          // other arguments for another chat: an open request of the same call is the same request
        var person = await h.PersonAsync(OldInstall.MemberId);
        var sheet = await person.HtmlAsync("/approvals/" + id);
        Assert.Contains("value=\"session\"", sheet);
        var done = await person.PostAsync("/approvals/" + id, false, ("do", "session"), ("fingerprint", fingerprint));
        Assert.Equal(HttpStatusCode.SeeOther, done.Status);
        return person;
    }

    [Fact]
    public async Task A_session_grant_signs_later_terminal_calls_of_that_chat_as_approved_for_the_exact_arguments()
    {
        await using var h = await DockerAsync();
        await SessionAsync(h);
        Assert.Equal("approved", await h.Data.ScalarAsync<string>("select state from tool_proposals"));          // the request itself is allowed once
        Assert.Equal(Terminal, await h.Data.ScalarAsync<string>("select tool from tool_chat_grants where ended_at is null"));

        var other = "{\"stack\":\"db\"}";
        var statement = await h.StatementAsync(Terminal, other, Chat);
        Assert.Equal("approved", statement.Text("mode"));
        var claims = ToolsHost.Claims(statement.Text("statement")!);
        Assert.Equal("approved", claims.GetProperty("mode").GetString());
        Assert.Equal(Terminal, claims.GetProperty("tool").GetString());
        Assert.Equal(ToolsHost.Fingerprint(other), claims.GetProperty("args").GetString());          // the fingerprint of THESE arguments, not a blanket
        Assert.False(claims.TryGetProperty("stp", out _) || claims.TryGetProperty("via", out _) || claims.TryGetProperty("chat", out _) || claims.TryGetProperty("cex", out _));
        Assert.Equal(1, await h.Data.ScalarAsync<int>("select uses from tool_chat_grants where tool is not null"));
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_proposals where state = 'waiting'"));          // no card, no proposal
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from tool_proposals"));
        Assert.Contains("stmt:approved:session", await h.Data.ScalarAsync<string>("select string_agg(result, ' ') from tool_audit"));
        // a second call is covered as well, with other arguments again
        Assert.Equal(ToolsHost.Fingerprint("{\"stack\":\"x\"}"), ToolsHost.Claims((await h.StatementAsync(Terminal, "{\"stack\":\"x\"}", Chat)).Text("statement")!).GetProperty("args").GetString());
        Assert.Equal(2, await h.Data.ScalarAsync<int>("select uses from tool_chat_grants where tool is not null"));
    }

    [Fact]
    public async Task A_session_grant_covers_no_other_chat_client_app_or_person_and_no_call_without_a_chat()
    {
        await using var h = await DockerAsync();
        await SessionAsync(h);
        Assert.Equal("approved", (await h.StatementAsync(Terminal, Args, Chat)).Text("mode"));
        Assert.NotEqual("approved", (await h.StatementAsync(Terminal, Args, "chat-bbbb-0002")).Text("mode"));          // another chat
        Assert.NotEqual("approved", (await h.StatementAsync(Terminal, Args)).Text("mode"));                           // no chat
        await h.ClientAsync("propose", ToolsHost.ClientB);
        Assert.NotEqual("approved", (await h.StatementAsync(Terminal, Args, Chat, client: ToolsHost.ClientB)).Text("mode"));          // another client of the person
        // another app: a second app the member has a role in, with the same tool and the same chat
        const string otherApp = "https://other.example.com";
        var app = Guid.NewGuid();
        await h.Data.ExecAsync("insert into oidc_apps (id, name, client_id, secret_hash, redirect_uris, roles) values ($1, 'Other', md5($1::text), 'seed-filler-hash-not-a-secret', $2, $3)", app, new[] { otherApp + "/signin-callback" }, new[] { "editor" });
        await h.Data.ExecAsync("insert into oidc_roles (app_id, user_id, role) values ($1, $2, 'editor')", app, OldInstall.MemberId);
        await h.LinkAsync(app, otherApp, "docker");          // the id "docker" at another origin is no docker app
        await h.Data.ExecAsync("insert into tool_client_apps (client_id, app_id, level) select id, $1, 'propose' from tool_clients where via_client = $2", app, ToolsHost.ClientA);
        Assert.NotEqual("approved", (await h.StatementAsync(Terminal, Args, Chat, app: otherApp)).Text("mode"));
        // another person (the owner, a client of their own, the same chat id)
        await h.Data.ExecAsync("insert into tool_clients (user_id, name, via_client) values ($1, 'the owner''s', 'client-owner-1')", OldInstall.OwnerId);
        await h.Data.ExecAsync("insert into tool_client_apps (client_id, app_id, level) select id, $1, 'propose' from tool_clients where via_client = 'client-owner-1'", h.AppId);
        Assert.NotEqual("approved", (await h.StatementAsync(Terminal, Args, Chat, sub: OldInstall.OwnerSub, client: "client-owner-1")).Text("mode"));
        Assert.Equal("approved", (await h.StatementAsync(Terminal, Args, Chat)).Text("mode"));          // and the yes stays with the first one
    }

    [Fact]
    public async Task A_session_grant_covers_no_other_tool_a_dangerous_one_still_asks_and_a_normal_one_needs_the_normal_yes()
    {
        await using var h = await DockerAsync();
        await SessionAsync(h);
        // another dangerous tool of the same app and chat still asks
        foreach (var tool in new[] { "remove_database", "uninstall_app_delete_data", "open_terminal2", "Open_Terminal" })
            Assert.NotEqual("approved", (await h.StatementAsync(tool, "{\"name\":\"x\"}", Chat)).Text("mode"));
        var again = await h.ProposeAsync("remove_database", "{\"name\":\"x\"}", "dangerous", Chat);
        Assert.Equal("waiting", again.Text("state"));
        // a normal tool is not covered: no normal grant, so no mode chat and no approved
        var normal = await h.StatementAsync("save_item", "{\"title\":\"x\"}", Chat);
        Assert.NotEqual("approved", normal.Text("mode"));
        Assert.NotEqual("chat", normal.Text("mode"));
        // with the normal yes the normal tool is covered, but the terminal still goes by its own grant only
        var routine = ToolsHost.ProposalOf(await h.ProposeAsync("save_item", "{\"title\":\"y\"}", "routine", Chat));
        var person = await h.PersonAsync(OldInstall.MemberId);
        await person.PostAsync("/approvals/" + routine, false, ("do", "chat"), ("fingerprint", await h.FingerprintOfAsync(routine)));
        Assert.Equal("chat", (await h.StatementAsync("save_item", "{\"title\":\"z\"}", Chat)).Text("mode"));
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants where tool is null and ended_at is null"));
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants where tool = 'open_terminal' and ended_at is null"));          // both can stand in one chat
        Assert.Equal("approved", (await h.StatementAsync(Terminal, Args, Chat)).Text("mode"));
        Assert.Equal(1, await h.Data.ScalarAsync<int>("select uses from tool_chat_grants where tool is null"));          // the normal grant was counted only for the normal call
    }

    [Fact]
    public async Task A_normal_yes_for_the_chat_never_covers_the_terminal()
    {
        await using var h = await DockerAsync();
        var routine = ToolsHost.ProposalOf(await h.ProposeAsync("save_item", "{\"title\":\"y\"}", "routine", Chat));
        var person = await h.PersonAsync(OldInstall.MemberId);
        await person.PostAsync("/approvals/" + routine, false, ("do", "chat"), ("fingerprint", await h.FingerprintOfAsync(routine)));
        Assert.Equal("chat", (await h.StatementAsync("save_item", "{\"title\":\"z\"}", Chat)).Text("mode"));
        var terminal = await h.StatementAsync(Terminal, Args, Chat);
        Assert.NotEqual("approved", terminal.Text("mode"));
        Assert.NotEqual("chat", terminal.Text("mode"));
        Assert.Equal("waiting", (await h.ProposeAsync(Terminal, Args, "dangerous", Chat)).Text("state"));
    }

    [Fact]
    public async Task Only_a_dangerous_terminal_request_of_a_chat_can_be_allowed_for_a_session()
    {
        await using var h = await DockerAsync();
        var person = await h.PersonAsync(OldInstall.MemberId);
        async Task<(HttpStatusCode Status, string Sheet)> TryAsync(string tool, string danger, string? chat)
        {
            var (id, fingerprint) = await AskAsync(h, tool, "{\"name\":\"" + Guid.NewGuid().ToString("N")[..8] + "\"}", chat, danger);
            var sheet = await person.HtmlAsync("/approvals/" + id);
            var post = await person.PostAsync("/approvals/" + id, false, ("do", "session"), ("fingerprint", fingerprint));
            Assert.Equal("waiting", await h.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", id));          // a refused choice allows nothing
            return (post.Status, sheet);
        }
        foreach (var tool in new[] { "remove_database", "uninstall_app_delete_data", "delete_item" })
        {
            var (status, sheet) = await TryAsync(tool, "dangerous", Chat);
            Assert.Equal(HttpStatusCode.UnprocessableEntity, status);
            Assert.DoesNotContain("value=\"session\"", sheet);
            Assert.Contains("Allow this dangerous request", sheet);          // the single button of every other dangerous tool
        }
        var (routine, routineSheet) = await TryAsync(Terminal, "routine", Chat);          // the mark is the AI app's word: a routine-marked terminal request has no session choice
        Assert.Equal(HttpStatusCode.UnprocessableEntity, routine);
        Assert.DoesNotContain("value=\"session\"", routineSheet);
        var (nochat, noChatSheet) = await TryAsync(Terminal, "dangerous", null);
        Assert.Equal(HttpStatusCode.UnprocessableEntity, nochat);
        Assert.DoesNotContain("value=\"session\"", noChatSheet);
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants"));
        Assert.NotEqual("approved", (await h.StatementAsync(Terminal, Args, Chat)).Text("mode"));          // nothing was granted
    }

    [Fact]
    public async Task The_sheet_of_a_terminal_request_has_the_two_choices_and_the_line_of_text()
    {
        await using var h = await DockerAsync();
        var (id, _) = await AskAsync(h);
        var person = await h.PersonAsync(OldInstall.MemberId);
        var sheet = await person.HtmlAsync("/approvals/" + id);
        Assert.Contains("Only this time", sheet);
        Assert.Contains("For this session", sheet);
        Assert.Contains("all terminals of this app in this chat, until the chat ends and 24 hours at the most", sheet);
        Assert.Contains("value=\"once\"", sheet);
        Assert.DoesNotContain("value=\"chat\"", sheet);
        // "Only this time" works as it did: this call only, no grant
        var fingerprint = await h.FingerprintOfAsync(id);
        Assert.Equal(HttpStatusCode.SeeOther, (await person.PostAsync("/approvals/" + id, false, ("do", "once"), ("fingerprint", fingerprint))).Status);
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants"));
        Assert.Equal("approved", (await h.StatementAsync(Terminal, Args, proposal: id)).Text("mode"));
        Assert.NotEqual("approved", (await h.StatementAsync(Terminal, "{\"stack\":\"other\"}", Chat)).Text("mode"));
    }

    [Fact]
    public async Task An_ended_or_expired_session_asks_again_and_never_lasts_more_than_a_day()
    {
        await using var h = await DockerAsync();
        var person = await SessionAsync(h);
        var ends = await h.Data.ScalarAsync<DateTime>("select expires_at from tool_chat_grants where tool is not null");
        Assert.True(new DateTimeOffset(DateTime.SpecifyKind(ends, DateTimeKind.Utc)) - h.Clock.GetUtcNow() <= TimeSpan.FromHours(24));
        h.Clock.Advance(TimeSpan.FromHours(23) + TimeSpan.FromMinutes(30));
        Assert.Equal("approved", (await h.StatementAsync(Terminal, Args, Chat)).Text("mode"));
        h.Clock.Advance(TimeSpan.FromMinutes(29) + TimeSpan.FromSeconds(30));          // under a minute left: asked again
        Assert.NotEqual("approved", (await h.StatementAsync(Terminal, Args, Chat)).Text("mode"));
        h.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.NotEqual("approved", (await h.StatementAsync(Terminal, Args, Chat)).Text("mode"));
        // a new yes is a new row once the old one is over (the first request was used or is still approved: the new one has other arguments)
        await h.Data.ExecAsync("update tool_proposals set state = 'expired'");
        await SessionAsync(h);
        Assert.Equal("approved", (await h.StatementAsync(Terminal, Args, Chat)).Text("mode"));
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants where tool is not null and ended_at is null"));
        _ = person;
    }

    [Fact]
    public async Task The_person_the_chat_the_level_and_a_stop_end_the_session()
    {
        await using var h = await DockerAsync();
        var client = await h.Data.ScalarAsync<Guid>("select id from tool_clients where via_client = $1", ToolsHost.ClientA);
        var chatB = new string('b', 32);          // the derived id of the AI app: 32 characters
        var person = await SessionAsync(h);
        await SessionAsync(h, chatB);
        Assert.Contains("open_terminal", await person.HtmlAsync("/approvals/chats"));          // the list names the tool
        // the person ends one
        var first = await h.Data.ScalarAsync<Guid>("select id from tool_chat_grants where chat = $1", Chat);
        Assert.Equal(HttpStatusCode.SeeOther, (await person.PostAsync("/approvals/chats", false, ("do", "one"), ("id", first.ToString()))).Status);
        Assert.NotEqual("approved", (await h.StatementAsync(Terminal, Args, Chat)).Text("mode"));
        Assert.Equal("approved", (await h.StatementAsync(Terminal, Args, chatB)).Text("mode"));
        // the AI app says the chat ended
        Assert.Equal(HttpStatusCode.NoContent, (await h.SendAsync(HttpMethod.Post, ToolPaths.ChatEnd, "{\"chat\":\"" + chatB + "\"}")).Status);
        Assert.Equal("chat_end", await h.Data.ScalarAsync<string>("select ended_by from tool_chat_grants where chat = $1", chatB));
        Assert.NotEqual("approved", (await h.StatementAsync(Terminal, Args, chatB)).Text("mode"));
        // a lowered level ends one, and giving the level back does not bring it back
        await SessionAsync(h, "chat-cccc-0003");
        await person.PostAsync("/approvals/clients", false, ("do", "level"), ("client", client.ToString()), ("app", h.AppId.ToString()), ("level", "read"));
        Assert.Equal("level", await h.Data.ScalarAsync<string>("select ended_by from tool_chat_grants where chat = 'chat-cccc-0003'"));
        await h.SetLevelAsync("propose");
        Assert.NotEqual("approved", (await h.StatementAsync(Terminal, Args, "chat-cccc-0003")).Text("mode"));
        // "end all" ends what is left
        await SessionAsync(h, "chat-dddd-0004");
        Assert.Equal(HttpStatusCode.SeeOther, (await person.PostAsync("/approvals/chats", false, ("do", "all"))).Status);
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants where ended_at is null"));
        Assert.NotEqual("approved", (await h.StatementAsync(Terminal, Args, "chat-dddd-0004")).Text("mode"));
    }

    [Fact]
    public async Task A_person_who_is_not_the_owner_of_the_request_or_is_signed_out_gets_no_session()
    {
        await using var h = await DockerAsync();
        var (id, fingerprint) = await AskAsync(h);
        var owner = await h.PersonAsync(OldInstall.OwnerId);
        var post = await owner.PostAsync("/approvals/" + id, false, ("do", "session"), ("fingerprint", fingerprint));
        Assert.NotEqual(HttpStatusCode.SeeOther, post.Status);
        using var request = new HttpRequestMessage(HttpMethod.Post, "/approvals/" + id) { Content = new FormUrlEncodedContent([new("do", "session"), new("fingerprint", fingerprint)]) };
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("X-Base", "1");
        using var anonymous = await h.Client.SendAsync(request);
        Assert.NotEqual(HttpStatusCode.SeeOther, anonymous.StatusCode);
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants"));
        Assert.Equal("waiting", await h.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", id));
        // a changed fingerprint refuses the choice
        var member = await h.PersonAsync(OldInstall.MemberId);
        Assert.NotEqual(HttpStatusCode.SeeOther, (await member.PostAsync("/approvals/" + id, false, ("do", "session"), ("fingerprint", new string('A', 43)))).Status);
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants"));
    }

    [Fact]
    public async Task A_call_with_outside_text_from_a_client_that_is_not_trusted_asks_again_even_with_a_running_session()
    {
        await using var h = await DockerAsync();
        await SessionAsync(h);
        await h.Data.ExecAsync("update tool_clients set trusted = false");
        var uses = () => h.Data.ScalarAsync<int>("select uses from tool_chat_grants where tool is not null");
        Assert.NotEqual("approved", (await h.StatementAsync(Terminal, Args, Chat, outside: true)).Text("mode"));          // outside text
        Assert.NotEqual("approved", (await h.StatementAsync(Terminal, Args, Chat)).Text("mode"));                           // the AI app says nothing: outside is assumed
        Assert.Equal(0, await uses());                                                                                       // a refused call is not counted
        Assert.Equal("approved", (await h.StatementAsync(Terminal, Args, Chat, outside: false)).Text("mode"));              // no outside text
        await h.Data.ExecAsync("update tool_clients set trusted = true");
        Assert.Equal("approved", (await h.StatementAsync(Terminal, Args, Chat, outside: true)).Text("mode"));               // a client the person trusts
        Assert.Equal(2, await uses());
        // the request for the sheet is still possible for the untrusted call (it asks again)
        await h.Data.ExecAsync("update tool_clients set trusted = false");
        Assert.Equal("waiting", (await h.ProposeAsync(Terminal, "{\"stack\":\"new\"}", "dangerous", Chat)).Text("state"));
    }

    [Fact]
    public async Task The_use_is_counted_by_the_same_statement_that_finds_the_grant_and_an_ended_one_is_never_used()
    {
        await using var h = await DockerAsync();
        var person = await SessionAsync(h);
        var results = await Task.WhenAll(Enumerable.Range(0, 8).Select(i => h.StatementAsync(Terminal, "{\"stack\":\"s" + i + "\"}", Chat)));
        var approved = results.Count(r => r.Text("mode") == "approved");
        Assert.Equal(8, approved);
        Assert.Equal(8, await h.Data.ScalarAsync<int>("select uses from tool_chat_grants where tool is not null"));
        var grant = await h.Data.ScalarAsync<Guid>("select id from tool_chat_grants where tool is not null");
        await person.PostAsync("/approvals/chats", false, ("do", "one"), ("id", grant.ToString()));
        Assert.NotEqual("approved", (await h.StatementAsync(Terminal, Args, Chat)).Text("mode"));
        Assert.Equal(8, await h.Data.ScalarAsync<int>("select uses from tool_chat_grants where tool is not null"));          // an ended grant counts nothing
    }

    [Fact]
    public async Task A_fresh_press_on_a_grant_that_is_nearly_over_gives_a_fresh_day_for_both_kinds()
    {
        await using var h = await DockerAsync();
        var person = await SessionAsync(h);
        var routine = ToolsHost.ProposalOf(await h.ProposeAsync("save_item", "{\"title\":\"y\"}", "routine", Chat));
        await person.PostAsync("/approvals/" + routine, false, ("do", "chat"), ("fingerprint", await h.FingerprintOfAsync(routine)));
        h.Clock.Advance(TimeSpan.FromHours(23) + TimeSpan.FromMinutes(59) + TimeSpan.FromSeconds(10));          // 50 seconds left: both would be refused
        Assert.NotEqual("approved", (await h.StatementAsync(Terminal, Args, Chat)).Text("mode"));
        Assert.NotEqual("chat", (await h.StatementAsync("save_item", "{\"title\":\"z\"}", Chat)).Text("mode"));
        await SessionAsync(h, Chat, "{\"stack\":\"again\"}");
        var routine2 = ToolsHost.ProposalOf(await h.ProposeAsync("save_item", "{\"title\":\"y2\"}", "routine", Chat));
        await person.PostAsync("/approvals/" + routine2, false, ("do", "chat"), ("fingerprint", await h.FingerprintOfAsync(routine2)));
        Assert.Equal(2, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants where ended_at is null"));
        Assert.Equal(2, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants where ended_by = 'expired'"));
        Assert.Equal(2, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants where ended_at is null and expires_at > $1", h.Clock.GetUtcNow().AddHours(23)));
        Assert.Equal("approved", (await h.StatementAsync(Terminal, Args, Chat)).Text("mode"));
        Assert.Equal("chat", (await h.StatementAsync("save_item", "{\"title\":\"z\"}", Chat)).Text("mode"));
    }

    [Fact]
    public async Task Only_the_app_at_the_docker_origin_gets_the_choice_whatever_id_it_calls_itself()
    {
        // an app with the id "docker" at another origin than the setting: no choice, and the service refuses it
        await using (var h = await DockerAsync("https://docker.example.com", "docker"))
        {
            var (id, fingerprint) = await AskAsync(h);
            var person = await h.PersonAsync(OldInstall.MemberId);
            Assert.DoesNotContain("value=\"session\"", await person.HtmlAsync("/approvals/" + id));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await person.PostAsync("/approvals/" + id, false, ("do", "session"), ("fingerprint", fingerprint))).Status);
            Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants"));
        }
        // no setting: nothing is grantable
        await using (var h = await DockerAsync(null, "docker"))
        {
            var (id, fingerprint) = await AskAsync(h);
            var person = await h.PersonAsync(OldInstall.MemberId);
            Assert.DoesNotContain("value=\"session\"", await person.HtmlAsync("/approvals/" + id));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, (await person.PostAsync("/approvals/" + id, false, ("do", "session"), ("fingerprint", fingerprint))).Status);
        }
        // the real docker origin, with an id that is not "docker": the choice is there and the grant works
        await using (var h = await DockerAsync(ToolsHost.AppOrigin, "my-docker"))
        {
            await SessionAsync(h);
            Assert.Equal("approved", (await h.StatementAsync(Terminal, "{\"stack\":\"s\"}", Chat)).Text("mode"));
        }
        // a grant never outlives the setting: the owner points the setting elsewhere and the next call asks again
        await using (var h = await DockerAsync())
        {
            await SessionAsync(h);
            await h.Data.ExecAsync("update instance_settings set value = to_jsonb('https://docker.example.com'::text) where key = 'store.dockerapp_origin'");
            Assert.NotEqual("approved", (await h.StatementAsync(Terminal, Args, Chat)).Text("mode"));
        }
    }

    [Fact]
    public void The_list_of_session_grantable_tools_names_the_terminal_of_the_docker_app_and_nothing_else()
    {
        const string docker = "https://docker.example.com";
        Assert.Equal(["open_terminal"], ToolRules.SessionTools);
        Assert.True(ToolRules.SessionGrantable(docker, docker, "open_terminal"));
        Assert.True(ToolRules.SessionGrantable("HTTPS://Docker.Example.com/", docker, "open_terminal"));          // the usual origin form
        foreach (var tool in new string?[] { "remove_database", "uninstall_app_delete_data", "terminal_send", "terminal_read", "close_terminal", "Open_Terminal", "open_terminal ", " open_terminal", "open_terminal2", "", null })
            Assert.False(ToolRules.SessionGrantable(docker, docker, tool), tool);
        foreach (var (app, setting) in new (string?, string?)[] { ("https://other.example.com", docker), (docker, "https://other.example.com"), (docker, null), (null, docker), (null, null), ("", ""), ("docker", "docker"), (docker + ":8443", docker), ("http://docker.example.com", docker) })
            Assert.False(ToolRules.SessionGrantable(app, setting, "open_terminal"), $"{app} / {setting}");
    }
}
