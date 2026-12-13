using System.Net;
using System.Text;
using Base.Accounts;
using Base.Data;
using JulOS.Tests.Hub;
using JulOS.Tests.Import;
using JulOS.Tools;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Tools;

/// <summary>
/// The chain of "Für diesen Chat" from end to end, with two real hosts of the base: the first is JulOS as the hub of statements (the door, the pages, the signing), the second is an app that has signed the person in through it and has the base's tool door. The statement the first
/// signs in the mode chat is carried to the second, which checks its signature, its chat, its app and its end (base decision 394) before anything else.
/// </summary>
public class ToolChatE2ETests
{
    private const string Chat = "chat-e2e-0001";

    private sealed class Chain : IAsyncDisposable
    {
        public required IssuerHubClientTests.World World;
        public required ToolsHost Hub;
        public required string AppKey;

        public static async Task<Chain> StartAsync()
        {
            var w = await IssuerHubClientTests.World.CreateAsync();
            var (_, session) = await w.SignInAsync(await w.Centre.SessionOfAsync(OldInstall.MemberId));          // the app knows the person by the sub the hub gave
            Assert.NotNull(session);
            var appKey = ConnectRules.NewKey();
            await w.Rp.Data.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, $2, 'The AI app', $3, $4, $5, now(), 'ai', $6)",
                CancellationToken.None, Guid.NewGuid(), ToolsHost.AiOrigin, ToolsHost.AiOrigin + "/connect/back", new[] { "tools" }, ConnectRules.Hash(appKey), IssuerHubClientTests.RpAddress);
            var satellite = await w.Centre.Data.ScalarAsync<Guid>("select id from oidc_apps where name = 'Satellite'", CancellationToken.None);
            // the app's own id in the claim "app" is the one the base app has: its BaseAppOptions.Id
            var hub = await ToolsHost.OverAsync(w.Centre, satellite, IssuerHubClientTests.RpAddress, JulOSHost.AppIdValue);
            return new Chain { World = w, Hub = hub, AppKey = appKey };
        }

        /// <summary>The statement goes to the app's tool door as a call of a tool the app does not have: what matters here is whether the statement is accepted (401 invalid_statement is the base's refusal of the statement itself).</summary>
        public async Task<(HttpStatusCode Status, string Body)> CallAsync(string statement, string tool = "save_item", string arguments = "{\"title\":\"x\"}")
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, "/api/mcp/v1") { Content = new StringContent($"{{\"jsonrpc\":\"2.0\",\"id\":1,\"method\":\"tools/call\",\"params\":{{\"name\":\"{tool}\",\"arguments\":{arguments}}}}}", Encoding.UTF8, "application/json") };
            request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + AppKey);
            request.Headers.TryAddWithoutValidation("X-Hub-Statement", statement);
            using var response = await World.Rp.Client.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }

        public async ValueTask DisposeAsync() { await Hub.DisposeAsync(); }
    }

    [Fact]
    public async Task A_statement_in_the_mode_chat_is_accepted_by_the_base_tool_door_of_the_app_and_a_wrong_app_or_chat_end_is_not()
    {
        await using var c = await Chain.StartAsync();
        var h = c.Hub;
        await h.ClientAsync("propose");
        var made = await h.ProposeAsync("save_item", "{\"title\":\"x\"}", "routine", Chat);
        var id = ToolsHost.ProposalOf(made);
        var person = await h.PersonAsync(OldInstall.MemberId);
        await person.PostAsync("/approvals/" + id, false, ("do", "chat"), ("fingerprint", await h.FingerprintOfAsync(id)));

        var statement = await h.StatementAsync(tool: "save_item", arguments: "{\"title\":\"later\"}", chat: Chat, app: IssuerHubClientTests.RpAddress);
        Assert.Equal("chat", statement.Text("mode"));
        var claims = ToolsHost.Claims(statement.Text("statement")!);
        Assert.Equal(JulOSHost.AppIdValue, claims.GetProperty("app").GetString());
        Assert.InRange(claims.GetProperty("cex").GetInt64() - claims.GetProperty("iat").GetInt64(), 1, 24 * 3600);

        var (status, body) = await c.CallAsync(statement.Text("statement")!, arguments: "{\"title\":\"later\"}");
        Assert.Contains("unknown_tool", body);                          // the statement was read, its signature, chat, app and end checked: only then the app looked for the tool (JulOS has none yet)
        Assert.NotEqual(HttpStatusCode.Unauthorized, status);
        // used once, like every statement
        var (again, replay) = await c.CallAsync(statement.Text("statement")!, arguments: "{\"title\":\"later\"}");
        Assert.Equal(HttpStatusCode.Unauthorized, again);
        Assert.Contains("invalid_statement", replay);
        // not the arguments of this call: refused too, a changed value is not the call the person said yes for
        var other = await h.StatementAsync(tool: "save_item", arguments: "{\"title\":\"later\"}", chat: Chat, app: IssuerHubClientTests.RpAddress);
        var (mismatch, _) = await c.CallAsync(other.Text("statement")!, arguments: "{\"title\":\"changed\"}");
        Assert.NotEqual(HttpStatusCode.OK, mismatch);
    }

    [Fact]
    public async Task A_chat_statement_for_another_app_id_or_with_an_end_over_a_day_is_refused_by_the_base_and_never_signed_by_the_hub()
    {
        await using var c = await Chain.StartAsync();
        var h = c.Hub;
        // what the hub would never sign: an app id that is not the app's own is signed (the link says it, and a link's client id is only the app's claim) and the base refuses it
        await h.Data.ExecAsync("update connected_apps set client_id = 'someone-else' where lower(origin) = lower($1)", IssuerHubClientTests.RpAddress);
        await h.ClientAsync("propose");
        var made = await h.ProposeAsync("save_item", "{\"title\":\"x\"}", "routine", Chat);
        var id = ToolsHost.ProposalOf(made);
        var person = await h.PersonAsync(OldInstall.MemberId);
        await person.PostAsync("/approvals/" + id, false, ("do", "chat"), ("fingerprint", await h.FingerprintOfAsync(id)));
        var statement = await h.StatementAsync(tool: "save_item", chat: Chat, app: IssuerHubClientTests.RpAddress);
        Assert.Equal("chat", statement.Text("mode"));
        var (status, body) = await c.CallAsync(statement.Text("statement")!);
        Assert.Equal(HttpStatusCode.Unauthorized, status);
        Assert.Contains("chat_app", body);

        // the signer itself refuses an end of more than 24 hours and a chat statement without a chat or an app
        await using var scope = h.Centre.Kit.App.Services.CreateAsyncScope();
        var signer = scope.ServiceProvider.GetRequiredService<JulOS.Hub.ToolSigner>();
        var now = h.Clock.GetUtcNow();
        var good = new JulOS.Hub.ToolStatementRequest(OldInstall.MemberSub, IssuerHubClientTests.RpAddress, "ai", "client-a-0001", "Claude Code", "save_item", ToolsHost.Fingerprint("{}"), JulOS.Hub.ToolMode.Chat, false, Chat, "julos", now.AddHours(1));
        Assert.Null(signer.Check(good));
        Assert.NotNull(signer.Check(good with { ChatEnds = now.AddHours(24).AddMinutes(1) }));
        Assert.NotNull(signer.Check(good with { ChatEnds = now.AddMinutes(-1) }));
        Assert.NotNull(signer.Check(good with { Chat = null }));
        Assert.NotNull(signer.Check(good with { ForApp = null }));
        Assert.NotNull(signer.Check(good with { Stp = true }));
        Assert.NotNull(signer.Check(good with { Mode = JulOS.Hub.ToolMode.Approved }));          // the chat's claims mean nothing in another mode
    }
}
