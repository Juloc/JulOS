using Base.Data;
using System.Net;
using System.Net.WebSockets;
using System.Security.Cryptography;
using System.Text.Json;
using JulOS.Hosts;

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
}
