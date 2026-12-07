using System.Net;
using System.Text.Json;
using JulOS.Tests.Import;
using JulOS.Tools;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Tools;

/// <summary>"Für diesen Chat" (decision 22): the person's yes for all normal tools of ONE app in ONE chat of ONE client, until the chat ends and 24 hours at most. What it lets the statement door sign, what it never covers and how it ends.</summary>
public class ToolChatGrantTests
{
    private const string Chat = "chat-aaaa-0001", OtherApp = "https://notes.example.com";

    /// <summary>The member's client at level propose, a request from <see cref="Chat"/> and the person's choice "Für diesen Chat" on its sheet.</summary>
    private static async Task<(ToolsHost.Person Person, Guid Client)> GrantedAsync(ToolsHost h, string chat = Chat, string danger = "routine")
    {
        var client = await h.ClientAsync("propose");
        var made = await h.ProposeAsync("save_item", "{\"title\":\"x\"}", danger, chat);
        var id = ToolsHost.ProposalOf(made);
        var person = await h.PersonAsync(OldInstall.MemberId);
        var sheet = await person.HtmlAsync("/approvals/" + id);
        Assert.Contains("value=\"chat\"", sheet);
        var done = await person.PostAsync("/approvals/" + id, false, ("do", "chat"), ("fingerprint", await h.FingerprintOfAsync(id)));
        Assert.Equal(HttpStatusCode.SeeOther, done.Status);
        return (person, client);
    }

    /// <summary>A second registered app the member has a role in, reachable for the AI app, where the client may also propose.</summary>
    private static async Task AnotherAppAsync(ToolsHost h)
    {
        var app = Guid.NewGuid();
        await h.Data.ExecAsync("insert into oidc_apps (id, name, client_id, secret_hash, redirect_uris, roles) values ($1, 'Notes', md5($1::text), 'seed-filler-hash-not-a-secret', $2, $3)", app, new[] { OtherApp + "/signin-callback" }, new[] { "editor" });
        await h.Data.ExecAsync("insert into oidc_roles (app_id, user_id, role) values ($1, $2, 'editor')", app, OldInstall.MemberId);
        await h.Data.ExecAsync("insert into tool_apps (app_id, origin, tool_app) values ($1, $2, 'notes')", app, OtherApp);
        await h.Data.ExecAsync("insert into tool_client_apps (client_id, app_id, level) select id, $1, 'propose' from tool_clients where via_client = $2", app, ToolsHost.ClientA);
    }

    [Fact]
    public async Task The_choice_lets_the_later_normal_calls_of_that_app_and_chat_be_signed_without_asking()
    {
        await using var h = await ToolsHost.StartAsync();
        await GrantedAsync(h);
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants where user_id = $1 and app_id = $2 and chat = $3 and ended_at is null", OldInstall.MemberId, h.AppId, Chat));
        Assert.Equal("approved", await h.Data.ScalarAsync<string>("select state from tool_proposals"));          // the request itself is allowed once, as "Nur dieses Mal" would

        // another tool, other values, no proposal: the mode is chat
        var statement = await h.StatementAsync(tool: "delete_item", arguments: "{\"id\":7}", chat: Chat);
        Assert.Equal("chat", statement.Text("mode"));
        var claims = ToolsHost.Claims(statement.Text("statement")!);
        Assert.Equal("chat", claims.GetProperty("mode").GetString());
        Assert.Equal(Chat, claims.GetProperty("chat").GetString());
        Assert.Equal(ToolsHost.ToolApp, claims.GetProperty("app").GetString());
        Assert.Equal(ToolsHost.Fingerprint("{\"id\":7}"), claims.GetProperty("args").GetString());          // the fingerprint of THESE arguments is still in the statement: the base checks it against the call
        Assert.False(claims.TryGetProperty("stp", out _) || claims.TryGetProperty("fp", out _));
        var iat = claims.GetProperty("iat").GetInt64();
        var cex = claims.GetProperty("cex").GetInt64();
        Assert.InRange(cex, iat + 1, iat + 24 * 3600);                                                          // never more than 24 hours after the statement was issued
        Assert.Equal(1, await h.Data.ScalarAsync<int>("select uses from tool_chat_grants"));
        // a call without a chat is not covered
        Assert.Equal("read", (await h.StatementAsync(tool: "delete_item", arguments: "{\"id\":7}")).Text("mode"));
        // a method only reads
        Assert.Equal("read", (await h.StatementAsync(tool: "tools/list", arguments: "{}", chat: Chat)).Text("mode"));
    }

    [Fact]
    public async Task The_chat_covers_only_that_app_that_chat_that_client_and_that_person()
    {
        await using var h = await ToolsHost.StartAsync();
        await GrantedAsync(h);
        await AnotherAppAsync(h);
        Assert.Equal("chat", (await h.StatementAsync(chat: Chat)).Text("mode"));
        Assert.Equal("read", (await h.StatementAsync(chat: Chat, app: OtherApp)).Text("mode"));                     // another app
        Assert.Equal("read", (await h.StatementAsync(chat: "chat-bbbb-0002")).Text("mode"));                        // another chat
        // another client of the same person (it has propose in the app, and no yes for this chat)
        await h.ClientAsync("propose", ToolsHost.ClientB);
        Assert.Equal("read", (await h.StatementAsync(chat: Chat, client: ToolsHost.ClientB)).Text("mode"));
        // another person: the owner with a client of its own and the same chat id
        await h.Data.ExecAsync("insert into tool_clients (user_id, name, via_client) values ($1, 'the owner''s', 'client-owner-1')", OldInstall.OwnerId);
        await h.Data.ExecAsync("insert into tool_client_apps (client_id, app_id, level) select id, $1, 'propose' from tool_clients where via_client = 'client-owner-1'", h.AppId);
        Assert.Equal("read", (await h.StatementAsync(chat: Chat, sub: OldInstall.OwnerSub, client: "client-owner-1")).Text("mode"));
        // the client of the member used for the owner is no client of the owner
        Assert.Equal("person_mismatch", (await h.StatementAsync(chat: Chat, sub: OldInstall.OwnerSub)).Code);
        // and the yes stays with the first one
        Assert.Equal("chat", (await h.StatementAsync(chat: Chat)).Text("mode"));
    }

    [Fact]
    public async Task The_chat_ends_with_its_time_and_a_yes_that_is_nearly_over_is_not_used()
    {
        await using var h = await ToolsHost.StartAsync();
        await GrantedAsync(h);
        h.Clock.Advance(TimeSpan.FromHours(23) + TimeSpan.FromMinutes(30));
        Assert.Equal("chat", (await h.StatementAsync(chat: Chat)).Text("mode"));
        h.Clock.Advance(TimeSpan.FromMinutes(29) + TimeSpan.FromSeconds(30));          // 30 seconds left: the base would refuse a statement that outlives the chat, so the person is asked again
        Assert.Equal("read", (await h.StatementAsync(chat: Chat)).Text("mode"));
        h.Clock.Advance(TimeSpan.FromMinutes(2));
        Assert.Equal("read", (await h.StatementAsync(chat: Chat)).Text("mode"));
        // the list shows it as over
        var page = await (await h.PersonAsync(OldInstall.MemberId)).HtmlAsync("/approvals/chats");
        Assert.Contains("Expired", page);
        // a new yes is possible once the old one is over: it is a new row (the old one is ended first)
        var made = await h.ProposeAsync("save_item", "{\"title\":\"y\"}", "routine", Chat);
        var person = await h.PersonAsync(OldInstall.MemberId);
        var id = ToolsHost.ProposalOf(made);
        await person.PostAsync("/approvals/" + id, false, ("do", "chat"), ("fingerprint", await h.FingerprintOfAsync(id)));
        Assert.Equal("chat", (await h.StatementAsync(chat: Chat)).Text("mode"));
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants where ended_at is null"));
    }

    [Fact]
    public async Task The_person_ends_one_or_all_and_the_next_call_asks_again()
    {
        await using var h = await ToolsHost.StartAsync();
        var (person, _) = await GrantedAsync(h);
        var other = await h.ProposeAsync("save_item", "{\"title\":\"z\"}", "routine", "chat-bbbb-0002");
        var otherId = ToolsHost.ProposalOf(other);
        await person.PostAsync("/approvals/" + otherId, false, ("do", "chat"), ("fingerprint", await h.FingerprintOfAsync(otherId)));
        Assert.Contains("chat-aaaa", await person.HtmlAsync("/approvals/chats"));
        var first = await h.Data.ScalarAsync<Guid>("select id from tool_chat_grants where chat = $1", Chat);

        var ended = await person.PostAsync("/approvals/chats", false, ("do", "one"), ("id", first.ToString()));
        Assert.Equal(HttpStatusCode.SeeOther, ended.Status);
        Assert.Equal("read", (await h.StatementAsync(chat: Chat)).Text("mode"));
        Assert.Equal("chat", (await h.StatementAsync(chat: "chat-bbbb-0002")).Text("mode"));
        Assert.Equal("person", await h.Data.ScalarAsync<string>("select ended_by from tool_chat_grants where id = $1", first));
        // ending it again is "not there", and another person's grant cannot be ended
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await person.PostAsync("/approvals/chats", false, ("do", "one"), ("id", first.ToString()))).Status);
        var owner = await h.PersonAsync(OldInstall.OwnerId);
        var second = await h.Data.ScalarAsync<Guid>("select id from tool_chat_grants where chat = 'chat-bbbb-0002'");
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await owner.PostAsync("/approvals/chats", false, ("do", "one"), ("id", second.ToString()))).Status);
        Assert.Equal("chat", (await h.StatementAsync(chat: "chat-bbbb-0002")).Text("mode"));

        Assert.Equal(HttpStatusCode.SeeOther, (await person.PostAsync("/approvals/chats", false, ("do", "all"))).Status);
        Assert.Equal("read", (await h.StatementAsync(chat: "chat-bbbb-0002")).Text("mode"));
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants where ended_at is null"));
        // the history of security names it
        Assert.Contains("tool.chat.end_all", await h.Data.ScalarAsync<string>("select string_agg(event, ' ') from account_audit"));
    }

    [Fact]
    public async Task A_lowered_level_a_blocked_client_and_a_stop_end_the_yes()
    {
        await using var h = await ToolsHost.StartAsync();
        var (person, client) = await GrantedAsync(h);
        await person.PostAsync("/approvals/clients", false, ("do", "level"), ("client", client.ToString()), ("app", h.AppId.ToString()), ("level", "read"));
        Assert.Equal("level", await h.Data.ScalarAsync<string>("select ended_by from tool_chat_grants"));
        Assert.Equal("read", (await h.StatementAsync(chat: Chat)).Text("mode"));
        // and when the level is given back the old yes is not back with it
        await h.SetLevelAsync("propose");
        Assert.Equal("read", (await h.StatementAsync(chat: Chat)).Text("mode"));

        // "Ablehnen und stoppen" on a later request
        var (person2, _) = await GrantedAsync(h, "chat-cccc-0003");
        var made = await h.ProposeAsync("save_item", "{\"title\":\"q\"}", "routine", "chat-cccc-0003");
        var id = ToolsHost.ProposalOf(made);
        await person2.PostAsync("/approvals/" + id, false, ("do", "stop"), ("fingerprint", await h.FingerprintOfAsync(id)));
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants where ended_at is null"));
        Assert.Equal("read", (await h.StatementAsync(chat: "chat-cccc-0003")).Text("mode"));
    }

    [Fact]
    public async Task A_dangerous_request_never_makes_a_yes_and_no_yes_makes_one_allowed_without_asking()
    {
        await using var h = await ToolsHost.StartAsync();
        var client = await h.ClientAsync("propose");
        // a dangerous request from a chat: the sheet has no chat button and the service refuses it (see the approval tests); nothing is granted
        var danger = await h.ProposeAsync("delete_item", "{\"id\":1}", "dangerous", Chat);
        var id = ToolsHost.ProposalOf(danger);
        var person = await h.PersonAsync(OldInstall.MemberId);
        Assert.DoesNotContain("value=\"chat\"", await person.HtmlAsync("/approvals/" + id));
        await person.PostAsync("/approvals/" + id, true, ("do", "chat"), ("fingerprint", await h.FingerprintOfAsync(id)));
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants"));

        // with a yes for the chat, a dangerous request of the same chat still waits for the person (the AI app asks for it when the app's gate answers approval_needed)
        await GrantedAsync(h);
        var later = await h.ProposeAsync("drop_everything", "{}", "dangerous", Chat);
        Assert.Equal("waiting", later.Text("state"));
        // and a routine one without a chat id has no button
        var plain = ToolsHost.ProposalOf(await h.ProposeAsync("save_item", "{\"title\":\"no chat\"}"));
        Assert.DoesNotContain("value=\"chat\"", await person.HtmlAsync("/approvals/" + plain));
        // a request that came from a client that may only read cannot be allowed for a chat any more
        var asked = ToolsHost.ProposalOf(await h.ProposeAsync("save_item", "{\"title\":\"late\"}", "routine", "chat-dddd-0004"));
        await h.SetLevelAsync("read");
        var late = await person.PostAsync("/approvals/" + asked, false, ("do", "chat"), ("fingerprint", await h.FingerprintOfAsync(asked)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, late.Status);
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants where chat = 'chat-dddd-0004'"));
        _ = client;
    }

    [Fact]
    public async Task A_yes_for_a_chat_cannot_be_stored_for_longer_than_a_day_and_the_statement_never_names_a_longer_end()
    {
        await using var h = await ToolsHost.StartAsync();
        var client = await h.ClientAsync("propose");
        await Assert.ThrowsAnyAsync<Exception>(() => h.Data.ExecAsync("insert into tool_chat_grants (user_id, client_id, app_id, chat, created_at, expires_at) values ($1, $2, $3, 'c', now(), now() + interval '25 hours')", OldInstall.MemberId, client, h.AppId));
        await GrantedAsync(h);
        var ends = await h.Data.ScalarAsync<DateTime>("select expires_at from tool_chat_grants");
        Assert.True(new DateTimeOffset(DateTime.SpecifyKind(ends, DateTimeKind.Utc)) - h.Clock.GetUtcNow() <= TimeSpan.FromHours(24));
        // a yes is never extended by use
        h.Clock.Advance(TimeSpan.FromHours(2));
        await h.StatementAsync(chat: Chat);
        Assert.Equal(ends, await h.Data.ScalarAsync<DateTime>("select expires_at from tool_chat_grants"));
    }

    [Fact]
    public async Task The_list_shows_only_the_own_grants_and_the_sweep_ends_the_expired_ones()
    {
        await using var h = await ToolsHost.StartAsync();
        var (person, _) = await GrantedAsync(h);
        var owner = await h.PersonAsync(OldInstall.OwnerId);
        Assert.Contains(Chat.Substring(0, 8), await person.HtmlAsync("/approvals/chats"));
        Assert.DoesNotContain(Chat.Substring(0, 8), await owner.HtmlAsync("/approvals/chats"));
        Assert.DoesNotContain("value=\"" + Chat + "\"", await person.HtmlAsync("/approvals/chats"));          // the form of a button carries the grant's id, never the chat
        h.Clock.Advance(TimeSpan.FromHours(25));
        await using var scope = h.Centre.Kit.App.Services.CreateAsyncScope();
        var requests = scope.ServiceProvider.GetRequiredService<Base.Service.RequestScope>();
        Assert.True((await requests.Run(scope.ServiceProvider.GetRequiredService<SweepToolApprovals>(), default(Base.Service.None), CancellationToken.None)).Ok);
        Assert.Equal("expired", await h.Data.ScalarAsync<string>("select ended_by from tool_chat_grants"));
    }
}
