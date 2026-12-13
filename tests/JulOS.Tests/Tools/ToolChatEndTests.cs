using System.Net;
using JulOS.Tests.Import;
using JulOS.Tools;

namespace JulOS.Tests.Tools;

/// <summary>The AI app says a chat ended (<c>POST /api/tools/v1/chats/end</c>): the grants of that client for that chat end, the next call asks again, nothing else is touched.</summary>
public class ToolChatEndTests
{
    private const string Chat = "aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa1", OtherChat = "bbbbbbbbbbbbbbbbbbbbbbbbbbbbbbb2";

    private static async Task GrantAsync(ToolsHost h, string chat)
    {
        var made = await h.ProposeAsync("save_item", "{\"title\":\"" + chat + "\"}", "routine", chat);
        var id = ToolsHost.ProposalOf(made);
        var person = await h.PersonAsync(OldInstall.MemberId);
        await person.PostAsync("/approvals/" + id, false, ("do", "chat"), ("fingerprint", await h.FingerprintOfAsync(id)));
    }

    [Fact]
    public async Task The_end_of_the_chat_ends_its_grant_and_the_next_call_asks_again_while_other_chats_and_clients_stay()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        await GrantAsync(h, Chat);
        await GrantAsync(h, OtherChat);
        // another client of the same person with a grant for the same chat id
        await h.ClientAsync("propose", ToolsHost.ClientB);
        await h.Data.ExecAsync("insert into tool_chat_grants (user_id, client_id, app_id, chat, expires_at) select user_id, id, $1, $2, now() + interval '1 hour' from tool_clients where via_client = $3", h.AppId, Chat, ToolsHost.ClientB);
        Assert.Equal("chat", (await h.StatementAsync(chat: Chat)).Text("mode"));

        var ended = await h.SendAsync(HttpMethod.Post, ToolPaths.ChatEnd, "{\"chat\":\"" + Chat + "\"}");
        Assert.Equal(HttpStatusCode.NoContent, ended.Status);
        Assert.Equal("read", (await h.StatementAsync(chat: Chat)).Text("mode"));
        Assert.Equal("chat", (await h.StatementAsync(chat: OtherChat)).Text("mode"));                                    // another chat
        Assert.Equal("chat", (await h.StatementAsync(chat: Chat, client: ToolsHost.ClientB)).Text("mode"));              // another client
        Assert.Equal("chat_end", await h.Data.ScalarAsync<string>("select ended_by from tool_chat_grants g join tool_clients c on c.id = g.client_id where g.chat = $1 and c.via_client = $2", Chat, ToolsHost.ClientA));
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from tool_audit where result = 'chat_end:1'"));
        // the list shows it
        Assert.Contains("Chat ended", await (await h.PersonAsync(OldInstall.MemberId)).HtmlAsync("/approvals/chats"));
    }

    [Theory]
    [InlineData("c")]
    [InlineData("a-chat_of-some-length")]
    [InlineData("0123456789012345678901234567890123456789012345678901234567890123")]
    public async Task A_chat_id_of_any_length_the_statement_accepts_can_be_ended_too(string chat)
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        await GrantAsync(h, chat);
        Assert.Equal("chat", (await h.StatementAsync(chat: chat)).Text("mode"));
        Assert.Equal(HttpStatusCode.NoContent, (await h.SendAsync(HttpMethod.Post, ToolPaths.ChatEnd, "{\"chat\":\"" + chat + "\"}")).Status);
        Assert.Equal("read", (await h.StatementAsync(chat: chat)).Text("mode"));
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from tool_chat_grants where chat = $1 and ended_by = 'chat_end'", chat));
    }

    [Fact]
    public async Task Nothing_to_end_is_still_204_and_a_second_end_is_a_no_op()
    {
        await using var h = await ToolsHost.StartAsync();
        Assert.Equal(HttpStatusCode.NoContent, (await h.SendAsync(HttpMethod.Post, ToolPaths.ChatEnd, "{\"chat\":\"" + Chat + "\"}", "unknown-client")).Status);          // not even a client
        await h.ClientAsync("propose");
        Assert.Equal(HttpStatusCode.NoContent, (await h.SendAsync(HttpMethod.Post, ToolPaths.ChatEnd, "{\"chat\":\"" + Chat + "\"}")).Status);
        await GrantAsync(h, Chat);
        Assert.Equal(HttpStatusCode.NoContent, (await h.SendAsync(HttpMethod.Post, ToolPaths.ChatEnd, "{\"chat\":\"" + Chat + "\"}")).Status);
        Assert.Equal(HttpStatusCode.NoContent, (await h.SendAsync(HttpMethod.Post, ToolPaths.ChatEnd, "{\"chat\":\"" + Chat + "\"}")).Status);
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from tool_audit where result like 'chat_end:%'"));
    }

    [Theory]
    [InlineData("{}")]
    [InlineData("{\"chat\":\"\"}")]
    [InlineData("{\"chat\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa+\"}")]
    [InlineData("{\"chat\":\"aaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaaa\"}")]
    [InlineData("{\"chat\":12}")]
    [InlineData("[]")]
    [InlineData("not json")]
    public async Task A_body_that_is_not_a_chat_id_is_400(string body)
    {
        await using var h = await ToolsHost.StartAsync();
        var answer = await h.SendAsync(HttpMethod.Post, ToolPaths.ChatEnd, body);
        Assert.Equal(HttpStatusCode.BadRequest, answer.Status);
        Assert.NotNull(answer.Code);
    }

    [Fact]
    public async Task Without_the_key_it_is_401()
    {
        await using var h = await ToolsHost.StartAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.SendAsync(HttpMethod.Post, ToolPaths.ChatEnd, "{\"chat\":\"" + Chat + "\"}", key: "wrong")).Status);
        using var bare = new HttpRequestMessage(HttpMethod.Post, ToolPaths.ChatEnd) { Content = new StringContent("{\"chat\":\"" + Chat + "\"}", System.Text.Encoding.UTF8, "application/json") };
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.Client.SendAsync(bare)).StatusCode);
    }
}
