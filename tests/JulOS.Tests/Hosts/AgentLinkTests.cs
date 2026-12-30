using Base.Data;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text;
using System.Text.Json;
using JulOS.Hosts;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging.Abstractions;

namespace JulOS.Tests.Hosts;

/// <summary>The link of the agent at the OLD path (step 6a, decision 47): the token as a Bearer header, the hello and the welcome as before, the person's page showing it online, and an agent that is removed or whose machine is deleted loses its link.</summary>
public class AgentLinkTests
{
    private static async Task<WebSocket> OpenAsync(HostsHost h, string token, string version = "0.7.1")
    {
        var ws = await h.ConnectAsync(token);
        Assert.Equal("welcome", await HostsHost.HelloAsync(ws, version));
        return ws;
    }

    private static async Task WaitAsync(Func<Task<bool>> condition)
    {
        for (var i = 0; i < 100 && !await condition(); i++) await Task.Delay(50);
        Assert.True(await condition());
    }

    [Fact]
    public async Task A_wrong_missing_or_removed_token_is_refused_and_a_right_one_is_welcomed()
    {
        await using var h = await HostsHost.StartAsync();
        var host = await h.AddHostAsync(h.Alice.Id, "Test Desktop");
        var token = await h.AddAgentAsync(h.Alice.Id, host);

        await Assert.ThrowsAnyAsync<Exception>(() => h.ConnectAsync("jat_wrong_token_0000000000000000000000000"));
        await Assert.ThrowsAnyAsync<Exception>(() => h.ConnectAsync(""));
        await Assert.ThrowsAnyAsync<Exception>(() => h.ConnectAsync(token + "x"));
        // not a WebSocket: the old answer (400), and without a token 401
        using (var plain = new HttpRequestMessage(HttpMethod.Get, HostPaths.Link)) { plain.Headers.TryAddWithoutValidation("Authorization", "Bearer " + token); Assert.Equal(HttpStatusCode.BadRequest, (await h.Kit.Client.SendAsync(plain)).StatusCode); }
        using (var bare = new HttpRequestMessage(HttpMethod.Get, HostPaths.Link)) Assert.Equal(HttpStatusCode.Unauthorized, (await h.Kit.Client.SendAsync(bare)).StatusCode);

        using var ws = await OpenAsync(h, token, "0.7.1");
        await WaitAsync(async () => await h.Kit.Data.ScalarAsync<string>("select version from agents where host_id = $1", CancellationToken.None, host) == "0.7.1");
        Assert.Equal("test-machine", await h.Kit.Data.ScalarAsync<string>("select hostname from hosts where id = $1", CancellationToken.None, host));
        Assert.Equal("desktop,host,sysinfo", string.Join(",", (await h.Kit.Data.ScalarAsync<string[]>("select caps from agents where host_id = $1", CancellationToken.None, host))!));
        Assert.Equal("updates", string.Join(",", (await h.Kit.Data.ScalarAsync<string[]>("select allow from agents where host_id = $1", CancellationToken.None, host))!));
    }

    [Fact]
    public async Task An_agent_that_is_too_old_is_told_bye_and_the_page_shows_a_connected_agent_online_only_to_its_owner()
    {
        await using var h = await HostsHost.StartAsync();
        var host = await h.AddHostAsync(h.Alice.Id, "Test Desktop");
        var token = await h.AddAgentAsync(h.Alice.Id, host);

        using (var old = await h.ConnectAsync(token))
        {
            Assert.Equal("bye", await HostsHost.HelloAsync(old, "0.2.0"));
        }
        using var ws = await OpenAsync(h, token);
        await WaitAsync(async () => (await h.GetAsync("/hosts", h.Alice)).Html.Contains("Online"));
        Assert.DoesNotContain("Online", (await h.GetAsync("/hosts", h.Bob)).Html);
        Assert.Contains("Online", (await h.GetAsync($"/hosts/{host}", h.Alice)).Html);
    }

    [Fact]
    public async Task Removing_the_agent_or_deleting_the_machine_closes_the_link_and_the_token_is_no_good_afterwards()
    {
        await using var h = await HostsHost.StartAsync();
        var host = await h.AddHostAsync(h.Alice.Id, "Test Desktop");
        var token = await h.AddAgentAsync(h.Alice.Id, host);
        using var ws = await OpenAsync(h, token);

        // another person cannot close it
        Assert.Equal(HttpStatusCode.NotFound, (await h.PostAsync($"/hosts/{host}/agent/remove", h.Bob)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await h.PostAsync($"/hosts/{host}/delete", h.Bob)).Status);

        Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync($"/hosts/{host}/agent/remove", h.Alice)).Status);
        Assert.Null(await HostsHost.ReceiveAsync(ws));                       // the server closed it
        await Assert.ThrowsAnyAsync<Exception>(() => h.ConnectAsync(token));

        var second = await h.AddAgentAsync(h.Alice.Id, host);
        using var ws2 = await OpenAsync(h, second);
        Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync($"/hosts/{host}/delete", h.Alice)).Status);
        Assert.Null(await HostsHost.ReceiveAsync(ws2));
        Assert.Equal(0, await h.CountAsync("agents"));
    }

    [Fact]
    public async Task The_update_orders_the_agent_with_the_fixed_path_and_the_sum_of_the_shipped_file()
    {
        await using var h = await HostsHost.StartAsync();
        var host = await h.AddHostAsync(h.Alice.Id, "Test Desktop");
        var token = await h.AddAgentAsync(h.Alice.Id, host);
        using var ws = await OpenAsync(h, token, "0.7.1");

        var post = h.PostAsync($"/hosts/{host}", h.Alice, ("do", "update"));
        var order = (await HostsHost.ReceiveAsync(ws))!.Value;
        Assert.Equal("update", order.GetProperty("t").GetString());
        Assert.Equal("/agent-files/julos-agent.py", order.GetProperty("path").GetString());
        Assert.Equal(HostsHost.ShippedVersion, order.GetProperty("version").GetString());
        Assert.Equal(Convert.ToHexStringLower(SHA256.HashData(await File.ReadAllBytesAsync(Path.Combine(h.Files, "julos-agent.py")))), order.GetProperty("sha256").GetString());
        await HostsHost.SendAsync(ws, new { t = "res", id = order.GetProperty("id").GetInt32(), status = 200, body = new { } });
        Assert.Equal(HttpStatusCode.SeeOther, (await post).Status);

        // another person's try does not reach this agent
        var other = await h.PostAsync($"/hosts/{host}", h.Bob, ("do", "update"));
        Assert.Equal(HttpStatusCode.NotFound, other.Status);
    }

    [Theory]
    [InlineData("unsigned", "no signature for the agent file")]
    [InlineData("bad_signature", "does not fit the file")]
    [InlineData("no_ssh_keygen", "openssh-client")]
    [InlineData("verify_failed", "could not check the signature")]
    [InlineData("made-up <b>word</b>", "The agent refused the update")]
    public async Task The_page_says_why_the_agent_did_not_install_and_shows_nothing_else_the_agent_sent(string code, string said)
    {
        await using var h = await HostsHost.StartAsync();
        var host = await h.AddHostAsync(h.Alice.Id, "Test Desktop");
        var token = await h.AddAgentAsync(h.Alice.Id, host);
        using var ws = await OpenAsync(h, token, "0.7.1");

        var post = h.PostAsync($"/hosts/{host}", h.Alice, ("do", "update"));
        var order = (await HostsHost.ReceiveAsync(ws))!.Value;
        await HostsHost.SendAsync(ws, new { t = "res", id = order.GetProperty("id").GetInt32(), status = 422, body = new { error = "text of the agent", code } });
        var page = await post;
        Assert.Contains(said, page.Html);
        Assert.DoesNotContain("text of the agent", page.Html);
        Assert.DoesNotContain("made-up", page.Html);
    }

    [Fact]
    public async Task An_agent_with_the_automatic_update_on_is_ordered_when_it_connects_behind()
    {
        await using var h = await HostsHost.StartAsync();
        var host = await h.AddHostAsync(h.Alice.Id, "Test Desktop");
        var token = await h.AddAgentAsync(h.Alice.Id, host);
        await h.Kit.Data.ExecAsync("update agents set auto_update = true where host_id = $1", CancellationToken.None, host);
        using var ws = await h.ConnectAsync(token);
        await HostsHost.SendAsync(ws, new { t = "hello", agent = "0.7.1", platform = "linux", caps = new[] { "desktop" } });
        var first = (await HostsHost.ReceiveAsync(ws))!.Value;
        Assert.Equal("welcome", first.GetProperty("t").GetString());
        var order = (await HostsHost.ReceiveAsync(ws))!.Value;
        Assert.Equal("update", order.GetProperty("t").GetString());
    }

    private static AgentLinks LinksOf(HostsHost h) => h.Kit.App.Services.GetRequiredService<AgentLinks>();

    [Fact]
    public async Task Pairing_a_role_again_closes_the_open_link_of_that_role_only_and_the_old_token_is_no_good()
    {
        await using var h = await HostsHost.StartAsync();
        var host = await h.AddHostAsync(h.Alice.Id, "Test Desktop");
        var hostToken = await h.AddAgentAsync(h.Alice.Id, host, role: AgentRoute.Host);
        var deskToken = await h.AddAgentAsync(h.Alice.Id, host, role: AgentRoute.Desktop);
        using var wsHost = await OpenAsync(h, hostToken);
        using var wsDesk = await OpenAsync(h, deskToken);
        var links = LinksOf(h);
        await WaitAsync(() => Task.FromResult(links.Status(host, "host") is not null && links.Status(host, "desktop") is not null));

        var enrolled = await h.EnrolAsync(await h.AddCodeAsync(h.Alice.Id, host, AgentRoute.Host));
        Assert.Equal(HttpStatusCode.OK, enrolled.Status);

        Assert.Null(await HostsHost.ReceiveAsync(wsHost));                          // the link of the old host token was closed by the server
        Assert.Null(links.Status(host, "host"));
        Assert.NotNull(links.Status(host, "desktop"));                              // the session agent was not touched
        await Assert.ThrowsAnyAsync<Exception>(() => h.ConnectAsync(hostToken));
        using var again = await OpenAsync(h, enrolled.Body.GetProperty("token").GetString()!);          // the new token works
        await WaitAsync(() => Task.FromResult(links.Status(host, "host") is not null));
    }

    [Fact]
    public async Task An_agent_removed_or_paired_again_while_its_hello_is_on_the_way_does_not_stay_connected()
    {
        await using var h = await HostsHost.StartAsync();
        var links = LinksOf(h);

        // removed after the token was checked and before the hello: nothing was registered yet, so the removal had nothing to close
        var host = await h.AddHostAsync(h.Alice.Id, "Test Desktop");
        var token = await h.AddAgentAsync(h.Alice.Id, host);
        using (var ws = await h.ConnectAsync(token))
        {
            Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync($"/hosts/{host}/agent/remove", h.Alice)).Status);
            Assert.Equal("welcome", await HostsHost.HelloAsync(ws));
            Assert.Null(await HostsHost.ReceiveAsync(ws));                          // closed by the server after the second look at the token
            Assert.Null(links.Status(host, "host"));
        }

        // paired again in the same gap
        var other = await h.AddHostAsync(h.Alice.Id, "Second");
        var old = await h.AddAgentAsync(h.Alice.Id, other);
        using (var ws = await h.ConnectAsync(old))
        {
            Assert.Equal(HttpStatusCode.OK, (await h.EnrolAsync(await h.AddCodeAsync(h.Alice.Id, other, AgentRoute.Host))).Status);
            Assert.Equal("welcome", await HostsHost.HelloAsync(ws));
            Assert.Null(await HostsHost.ReceiveAsync(ws));
            Assert.Null(links.Status(other, "host"));
        }

        // the machine deleted in the gap
        var gone = await h.AddHostAsync(h.Alice.Id, "Third");
        var goneToken = await h.AddAgentAsync(h.Alice.Id, gone);
        using (var ws = await h.ConnectAsync(goneToken))
        {
            Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync($"/hosts/{gone}/delete", h.Alice)).Status);
            Assert.Equal("welcome", await HostsHost.HelloAsync(ws));
            Assert.Null(await HostsHost.ReceiveAsync(ws));
            Assert.Null(links.Status(gone, "host"));
        }
    }

    [Fact]
    public async Task A_link_whose_token_is_no_longer_valid_is_taken_out_again_and_so_is_one_whose_check_fails()
    {
        var links = new AgentLinks(NullLogger<AgentLinks>.Instance);
        var (host, user) = (Guid.NewGuid(), Guid.NewGuid());
        foreach (var check in new Func<Task<bool>>[] { () => Task.FromResult(false), () => throw new InvalidOperationException("the database is not there") })
        {
            var socket = new FakeSocket();
            await links.RunAsync(socket, host, user, "host", false, "0.9.0", _ => Task.CompletedTask, CancellationToken.None, stillValid: check);
            Assert.Null(links.Status(host, "host"));
            Assert.Equal(WebSocketState.Aborted, socket.State);
        }
        var good = new FakeSocket();
        var run = links.RunAsync(good, host, user, "host", false, "0.9.0", _ => Task.CompletedTask, CancellationToken.None, stillValid: () => Task.FromResult(true));
        await WaitAsync(() => Task.FromResult(links.Status(host, "host") is not null));
        good.Abort();
        await run;
        Assert.Null(links.Status(host, "host"));
    }

    [Fact]
    public async Task Links_that_register_at_the_same_moment_for_one_place_leave_exactly_one_open_and_close_all_others()
    {
        var links = new AgentLinks(NullLogger<AgentLinks>.Instance);
        var (host, user) = (Guid.NewGuid(), Guid.NewGuid());
        for (var round = 0; round < 25; round++)
        {
            var sockets = Enumerable.Range(0, 16).Select(_ => new FakeSocket()).ToList();
            var go = new TaskCompletionSource();
            var runs = sockets.Select(s => Task.Run(async () => { await go.Task; await links.RunAsync(s, host, user, "host", false, "0.9.0", _ => Task.CompletedTask, CancellationToken.None, stillValid: () => Task.FromResult(true)); })).ToList();
            go.SetResult();
            // every replaced link is closed by the server, so every run but one ends; one that was overwritten without being closed would run on
            await WaitAsync(() => Task.FromResult(runs.Count(r => r.IsCompleted) == sockets.Count - 1));
            var open = Assert.Single(sockets, s => s.State == WebSocketState.Open);
            Assert.NotNull(links.Status(host, "host"));
            open.Abort();
            await Task.WhenAll(runs);
            Assert.Null(links.Status(host, "host"));
        }
    }

    /// <summary>A WebSocket of an agent that sends its hello at once and then waits until the server closes it.</summary>
    internal sealed class FakeSocket(string version = "0.9.0", bool takesUpdates = false, bool breaks = false) : WebSocket
    {
        private readonly System.Threading.Channels.Channel<byte[]> _replies = System.Threading.Channels.Channel.CreateUnbounded<byte[]>();
        private readonly byte[] _hello = Encoding.UTF8.GetBytes("""{"t":"hello","agent":"0.9.0","platform":"linux","caps":["host"]}""".Replace("0.9.0", version));
        private readonly TaskCompletionSource _closed = new(TaskCreationOptions.RunContinuationsAsynchronously);
        private int _received;
        private WebSocketState _state = WebSocketState.Open;

        public override WebSocketCloseStatus? CloseStatus => null;
        public override string? CloseStatusDescription => null;
        public override WebSocketState State => _state;
        public override string? SubProtocol => null;

        public override void Abort() { _state = WebSocketState.Aborted; _closed.TrySetResult(); }
        public override void Dispose() => Abort();
        public override Task CloseAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) { Abort(); return Task.CompletedTask; }
        public override Task CloseOutputAsync(WebSocketCloseStatus closeStatus, string? statusDescription, CancellationToken cancellationToken) => Task.CompletedTask;
        public override Task SendAsync(ArraySegment<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken) => Task.CompletedTask;
        public override ValueTask SendAsync(ReadOnlyMemory<byte> buffer, WebSocketMessageType messageType, bool endOfMessage, CancellationToken cancellationToken)
        {
            using var doc = System.Text.Json.JsonDocument.Parse(buffer);
            if (doc.RootElement.GetProperty("t").GetString() != "update") return ValueTask.CompletedTask;
            if (breaks) throw new NotSupportedException("a link that breaks in an unforeseen way");
            if (takesUpdates) _replies.Writer.TryWrite(Encoding.UTF8.GetBytes("{\"t\":\"res\",\"id\":" + doc.RootElement.GetProperty("id").GetInt32() + ",\"status\":200,\"body\":{}}"));
            return ValueTask.CompletedTask;
        }

        public override async Task<WebSocketReceiveResult> ReceiveAsync(ArraySegment<byte> buffer, CancellationToken cancellationToken)
        {
            if (Interlocked.Increment(ref _received) == 1)
            {
                Array.Copy(_hello, 0, buffer.Array!, buffer.Offset, _hello.Length);
                return new WebSocketReceiveResult(_hello.Length, WebSocketMessageType.Text, true);
            }
            var reply = _replies.Reader.ReadAsync(cancellationToken).AsTask();
            if (await Task.WhenAny(reply, _closed.Task) == reply)
            {
                var bytes = await reply;
                Array.Copy(bytes, 0, buffer.Array!, buffer.Offset, bytes.Length);
                return new WebSocketReceiveResult(bytes.Length, WebSocketMessageType.Text, true);
            }
            return new WebSocketReceiveResult(0, WebSocketMessageType.Close, true);
        }
    }
}
