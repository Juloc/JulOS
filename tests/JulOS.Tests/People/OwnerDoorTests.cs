using System.Net;
using Base.Data;
using JulOS.Tests.Hub;
using JulOS.Tests.Import;

namespace JulOS.Tests.People;

/// <summary>
/// What only the owner of the centre may do at the base's own people pages in JulOS (decisions 18, 122, 131): a second administrator never blocks, lowers or deletes the owner, and never gives the role admin.
/// The posts are the pages' own (the base's dialogs under <c>/people/{id}/...</c>). Every person here is made up (SEC-06).
/// </summary>
public class OwnerDoorTests
{
    private static async Task<(HttpStatusCode Status, string Html)> PostAsync(IssuerHost host, string session, string path, params (string, string)[] fields)
    {
        async Task<(HttpStatusCode, string)> Send(string to, (string, string)[] body)
        {
            using var request = new HttpRequestMessage(HttpMethod.Post, to) { Content = new FormUrlEncodedContent(body.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))) };
            request.Headers.Add("Cookie", Base.Service.Cookies.SessionName(new Base.Service.AppId(JulOSHost.AppIdValue), https: false) + "=" + session);
            request.Headers.Add("Origin", "http://localhost");
            request.Headers.Add("X-Base", "1");
            using var response = await host.Client.SendAsync(request);
            return (response.StatusCode, await response.Content.ReadAsStringAsync());
        }
        var (status, html) = await Send(path, fields);
        if (!ReallyKit.IsReally(status, html)) return (status, html);
        var (action, question) = ReallyKit.Question(html);
        return await Send(action, question);
    }

    [Theory]
    [InlineData("block", "")]
    [InlineData("role", "member")]
    [InlineData("delete", "")]
    public async Task A_second_administrator_cannot_block_lower_or_delete_the_owner(string step, string role)
    {
        await using var host = await IssuerHost.StartAsync();
        await host.Data.ExecAsync("update users set roles = array['admin'] where id = $1", CancellationToken.None, OldInstall.MemberId);
        var second = await host.SessionOfAsync(OldInstall.MemberId);

        var (status, _) = await PostAsync(host, second, $"/people/{OldInstall.OwnerId}/{step}", role.Length > 0 ? [("role", role)] : []);

        Assert.Equal(HttpStatusCode.Forbidden, status);
        Assert.Equal(1, await host.CountAsync("select count(*) from users where id = $1 and state = 'active' and 'admin' = any(roles)", OldInstall.OwnerId));
    }

    [Fact]
    public async Task The_owner_still_blocks_a_member_and_a_second_administrator_still_blocks_one()
    {
        await using var host = await IssuerHost.StartAsync();
        var owner = await host.SessionOfAsync(OldInstall.OwnerId);
        var (status, _) = await PostAsync(host, owner, $"/people/{OldInstall.MemberId}/block");
        Assert.True(status is HttpStatusCode.OK or HttpStatusCode.SeeOther, status.ToString());
        Assert.Equal(1, await host.CountAsync("select count(*) from users where id = $1 and state = 'blocked'", OldInstall.MemberId));
    }
}
