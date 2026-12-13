using System.Net;
using Base.Accounts;
using JulOS.Tests.Import;
using JulOS.Tools;

namespace JulOS.Tests.Tools;

/// <summary>The door of the hub's statements for the AI app (decisions 22 to 27): who may ask, which person and client it is for, what mode it signs and what the statement says.</summary>
public class ToolStatementTests
{
    [Fact]
    public async Task Only_the_connect_key_of_the_AI_app_opens_the_door()
    {
        await using var h = await ToolsHost.StartAsync();
        Assert.Equal(HttpStatusCode.Forbidden, (await h.StatementAsync()).Status);          // the key of the AI app reaches the service (403 not_permitted: the client has no level yet)
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.SendAsync(HttpMethod.Post, ToolPaths.Statement, "{}", key: "not-a-key")).Status);
        // another app that holds the scope tools (anybody the person let in on the consent page): a key, the scope, but not the address of the AI app
        var other = ConnectRules.NewKey();
        await h.Data.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, 'https://other.example.com', 'Other', 'https://other.example.com/back', $2, $3, now(), 'other', $4)",
            Guid.NewGuid(), new[] { "tools" }, ConnectRules.Hash(other), OldInstall.IssuerAddress);
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.SendAsync(HttpMethod.Post, ToolPaths.Statement, "{}", key: other)).Status);
        // the key of the AI app without the scope
        await h.Data.ExecAsync("update connected_apps set scopes = '{}' where origin = $1", ToolsHost.AiOrigin);
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.SendAsync(HttpMethod.Post, ToolPaths.Statement, "{}")).Status);
        await h.Data.ExecAsync("update connected_apps set scopes = array['tools'] where origin = $1", ToolsHost.AiOrigin);
        // the headers of the client are checked after the key
        Assert.Equal("bad_client", (await h.SendAsync(HttpMethod.Post, ToolPaths.Statement, "{}", client: "has space")).Code);
        Assert.Equal("bad_client", (await h.SendAsync(HttpMethod.Post, ToolPaths.Statement, "{}", client: null)).Code);
    }

    [Fact]
    public async Task Without_the_address_of_the_AI_app_nobody_comes_in()
    {
        await using var h = await ToolsHost.StartAsync(connectAi: false);
        var key = ConnectRules.NewKey();
        await h.Data.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, $4, 'AI', $4 || '/back', $2, $3, now(), 'ai', $5)",
            Guid.NewGuid(), new[] { "tools" }, ConnectRules.Hash(key), ToolsHost.AiOrigin, OldInstall.IssuerAddress);
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.SendAsync(HttpMethod.Post, ToolPaths.Statement, "{}", key: key)).Status);
    }

    [Fact]
    public async Task A_client_is_made_for_the_person_and_starts_without_any_access()
    {
        await using var h = await ToolsHost.StartAsync();
        var first = await h.StatementAsync();
        Assert.Equal(HttpStatusCode.Forbidden, first.Status);
        Assert.Equal("not_permitted", first.Code);
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from tool_clients where user_id = $1 and via_client = $2 and kind = 'agent' and name like 'über die KI-App: Claude Code'", OldInstall.MemberId, ToolsHost.ClientA));
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from tool_client_apps"));
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from tool_audit where result = 'not_permitted' and user_id = $1", OldInstall.MemberId));
    }

    [Fact]
    public async Task The_mode_comes_from_the_records_and_never_from_the_AI_app()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("read");
        Assert.Equal("read", (await h.StatementAsync()).Text("mode"));
        await h.SetLevelAsync("propose");
        Assert.Equal("read", (await h.StatementAsync()).Text("mode"));                                              // an outside agent the person does not trust is never freed
        Assert.Equal("read", (await h.StatementAsync(tool: "tools/list", arguments: "{}")).Text("mode"));          // a method only reads
        Assert.Equal("read", (await h.StatementAsync(outside: false)).Text("mode"));                               // the AI app's word "no outside text" counts for its own assistant only, and this client is an agent
        await h.Data.ExecAsync("update tool_clients set trusted = true where via_client = $1", ToolsHost.ClientA);
        Assert.Equal("freed", (await h.StatementAsync()).Text("mode"));                                             // the person trusts this agent
        await h.Data.ExecAsync("update tool_clients set trusted = false where via_client = $1", ToolsHost.ClientA);
        // the AI app's own assistant, which has seen no outside text, is freed; one that has is not
        var assistant = await h.StatementAsync(kind: "assistant", client: ToolsHost.ClientB);
        Assert.Equal("not_permitted", assistant.Code);
        await h.SetLevelAsync("propose", ToolsHost.ClientB);
        Assert.Equal("freed", (await h.StatementAsync(kind: "assistant", outside: false, client: ToolsHost.ClientB)).Text("mode"));
        Assert.Equal("read", (await h.StatementAsync(kind: "assistant", outside: true, client: ToolsHost.ClientB)).Text("mode"));
    }

    [Fact]
    public async Task What_the_statement_says_is_what_the_base_will_check()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("read");
        var answer = await h.StatementAsync(arguments: "{\"b\":1,\"a\":[2,3]}");
        var claims = ToolsHost.Claims(answer.Text("statement")!);
        Assert.Equal(OldInstall.IssuerAddress, claims.GetProperty("iss").GetString());
        Assert.Equal(ToolsHost.AppOrigin, claims.GetProperty("aud").GetString());
        Assert.Equal(OldInstall.MemberSub.ToString(), claims.GetProperty("sub").GetString());
        Assert.Equal("ai", claims.GetProperty("azp").GetString());
        Assert.Equal(ToolsHost.ClientA, claims.GetProperty("cli").GetProperty("id").GetString());
        Assert.Equal("über die KI-App: Claude Code", claims.GetProperty("cli").GetProperty("name").GetString());
        Assert.Equal("save_item", claims.GetProperty("tool").GetString());
        Assert.Equal(ToolsHost.Fingerprint("{\"a\":[2,3],\"b\":1}"), claims.GetProperty("args").GetString());          // the key order of the arguments does not matter: the fingerprint is the one of the canonical form
        Assert.Equal("read", claims.GetProperty("mode").GetString());
        Assert.False(claims.TryGetProperty("chat", out _) || claims.TryGetProperty("cex", out _) || claims.TryGetProperty("stp", out _));
        Assert.True(claims.GetProperty("exp").GetInt64() - claims.GetProperty("iat").GetInt64() <= 60);
    }

    [Fact]
    public async Task App_person_and_role_share_one_refusal_and_arguments_that_cannot_be_hashed_are_refused()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        foreach (var refused in new[]
        {
            await h.StatementAsync(sub: Guid.NewGuid()),                                         // nobody
            await h.StatementAsync(sub: OldInstall.GuestSub),                                    // a person with no role in this app
            await h.StatementAsync(app: "https://unknown.example.com"),                          // an app that is not made reachable
            await h.StatementAsync(sub: OldInstall.PendingSub),                                  // a person whose sign-in was never finished is not an active person
        }) { Assert.Equal(HttpStatusCode.NotFound, refused.Status); Assert.Equal("not_found", refused.Code); }
        await h.Data.ExecAsync("update oidc_apps set enabled = false where id = $1", OldInstall.AppId);
        Assert.Equal("not_found", (await h.StatementAsync()).Code);                               // a blocked app is not reachable
        await h.Data.ExecAsync("update oidc_apps set enabled = true where id = $1", OldInstall.AppId);
        Assert.Equal("bad_args", (await h.StatementAsync(arguments: "{\"a\":1,\"a\":2}")).Code);    // input RFC 8785 forbids cannot be fingerprinted (the app's door refuses case twins and inexact numbers itself, decision 352)
        Assert.Equal("bad_request", (await h.StatementAsync(tool: "has space")).Code);
        Assert.Equal("bad_request", (await h.StatementAsync(kind: "robot")).Code);
        Assert.Equal("bad_request", (await h.StatementAsync(chat: "not valid!")).Code);
    }

    [Fact]
    public async Task A_client_belongs_to_one_person_and_a_blocked_client_is_refused()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        // the owner is admin in every app; the client of the member is not theirs
        var mismatch = await h.StatementAsync(sub: OldInstall.OwnerSub);
        Assert.Equal(HttpStatusCode.Forbidden, mismatch.Status);
        Assert.Equal("person_mismatch", mismatch.Code);
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from tool_audit where result = 'person_mismatch' and user_id = $1", OldInstall.MemberId));          // the history is the client's person's
        await h.Data.ExecAsync("update tool_clients set active = false where via_client = $1", ToolsHost.ClientA);
        Assert.Equal("client_blocked", (await h.StatementAsync()).Code);
    }
}
