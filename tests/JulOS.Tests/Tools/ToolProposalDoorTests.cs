using System.Net;
using JulOS.Tests.Import;
using JulOS.Tools;

namespace JulOS.Tests.Tools;

/// <summary>The rest of the door of the proposals: what the AI app may do with its own request (read it, stop waiting, take the approved values once, end it) and the limits that keep a flood of requests away from the person.</summary>
public class ToolProposalDoorTests
{
    private static string Path(Guid id, string end = "") => ToolPaths.Proposals + "/" + id + end;

    [Fact]
    public async Task The_approved_values_of_a_request_the_agent_stopped_waiting_for_are_given_once_and_wiped()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var id = ToolsHost.ProposalOf(await h.ProposeAsync("save_item", "{\"title\":\"later\",\"n\":[1,2]}"));
        var person = await h.PersonAsync(OldInstall.MemberId);
        // not approved yet, not gone: nothing to take
        Assert.Equal("values_not_available", (await h.SendAsync(HttpMethod.Post, Path(id, "/values"), "{}")).Code);
        Assert.Equal(HttpStatusCode.NoContent, (await h.SendAsync(HttpMethod.Post, Path(id, "/gone"), "{}")).Status);
        Assert.True((await h.SendAsync(HttpMethod.Get, Path(id))).Body.GetProperty("gone").GetBoolean());
        await person.PostAsync("/approvals/" + id, false, ("do", "once"), ("fingerprint", await h.FingerprintOfAsync(id)));

        var values = await h.SendAsync(HttpMethod.Post, Path(id, "/values"), "{}");
        Assert.Equal(HttpStatusCode.OK, values.Status);
        Assert.Equal("save_item", values.Text("tool"));
        Assert.Equal("later", values.Body.GetProperty("arguments").GetProperty("title").GetString());
        Assert.Equal("values_not_available", (await h.SendAsync(HttpMethod.Post, Path(id, "/values"), "{}")).Code);          // once
        Assert.Null(await h.Data.ScalarAsync<byte[]?>("select args_sealed from tool_proposals where id = $1", id));
    }

    [Fact]
    public async Task Ending_a_request_wipes_its_values_and_the_second_end_changes_nothing()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var id = ToolsHost.ProposalOf(await h.ProposeAsync());
        var person = await h.PersonAsync(OldInstall.MemberId);
        await person.PostAsync("/approvals/" + id, false, ("do", "once"), ("fingerprint", await h.FingerprintOfAsync(id)));
        await h.StatementAsync(proposal: id);
        Assert.Equal("bad_request", (await h.SendAsync(HttpMethod.Post, Path(id, "/end"), "{}")).Code);                       // a code is needed
        Assert.Equal(HttpStatusCode.NoContent, (await h.SendAsync(HttpMethod.Post, Path(id, "/end"), "{\"code\":\"ok\"}")).Status);
        Assert.Equal("done", await h.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", id));
        Assert.Equal(HttpStatusCode.NoContent, (await h.SendAsync(HttpMethod.Post, Path(id, "/end"), "{\"code\":\"failed_later\"}")).Status);
        Assert.Equal("ok", await h.Data.ScalarAsync<string>("select result_code from tool_proposals where id = $1", id));        // the first counts
        Assert.Null(await h.Data.ScalarAsync<byte[]?>("select args_sealed from tool_proposals where id = $1", id));
        // a finished request answers at once, also with a wait
        var state = await h.SendAsync(HttpMethod.Get, Path(id) + "?wait=20");
        Assert.Equal("done", state.Text("state"));
    }

    [Fact]
    public async Task Another_client_cannot_read_stop_take_or_end_a_request_of_a_client_and_an_unknown_id_is_the_same_answer()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        var id = ToolsHost.ProposalOf(await h.ProposeAsync());
        await h.ClientAsync("propose", ToolsHost.ClientB);
        foreach (var (method, end) in new[] { (HttpMethod.Get, ""), (HttpMethod.Post, "/gone"), (HttpMethod.Post, "/values"), (HttpMethod.Post, "/end") })
        {
            var other = await h.SendAsync(method, Path(id, end), method == HttpMethod.Post ? "{\"code\":\"ok\"}" : null, ToolsHost.ClientB);
            var unknown = await h.SendAsync(method, Path(Guid.NewGuid(), end), method == HttpMethod.Post ? "{\"code\":\"ok\"}" : null, ToolsHost.ClientB);
            Assert.Equal(HttpStatusCode.NotFound, other.Status);
            Assert.Equal(unknown.Raw, other.Raw);
        }
        Assert.Equal("waiting", await h.Data.ScalarAsync<string>("select state from tool_proposals where id = $1", id));
    }

    [Fact]
    public async Task Too_many_waiting_requests_of_one_client_are_refused_and_the_arguments_are_capped()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        for (var i = 0; i < ToolProposals.MaxWaitingPerClient; i++) Assert.Equal(HttpStatusCode.Created, (await h.ProposeAsync("save_item", "{\"n\":" + i + "}")).Status);
        var sixth = await h.ProposeAsync("save_item", "{\"n\":99}");
        Assert.Equal(HttpStatusCode.TooManyRequests, sixth.Status);
        Assert.Equal("too_many_waiting", sixth.Code);
        Assert.NotNull(sixth.RetryAfter);
        // the same request again is not a new one and is still answered
        Assert.Equal(HttpStatusCode.OK, (await h.ProposeAsync("save_item", "{\"n\":0}")).Status);
        // arguments of more than 64 KB
        var big = await h.ProposeAsync("other_tool", "{\"text\":\"" + new string('x', 66_000) + "\"}");
        Assert.Equal("bad_args", big.Code);
        // a critical tool never runs on an approval, and a method is no tool to ask about
        Assert.Equal("critical_refused", (await h.ProposeAsync("tool_c", "{}", "critical")).Code);
        Assert.Equal("bad_request", (await h.ProposeAsync("tools/list", "{}")).Code);
        Assert.Equal("bad_request", (await h.ProposeAsync("tool_d", "{}", "weird")).Code);
    }

    [Fact]
    public async Task A_proposal_of_a_person_without_a_role_or_for_an_unknown_app_is_not_found_and_the_door_is_closed_to_anything_but_the_key()
    {
        await using var h = await ToolsHost.StartAsync();
        await h.ClientAsync("propose");
        Assert.Equal(HttpStatusCode.NotFound, (await h.ProposeAsync(sub: OldInstall.GuestSub)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.SendAsync(HttpMethod.Post, ToolPaths.Proposals, "{}", key: "nope")).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.SendAsync(HttpMethod.Get, Path(Guid.NewGuid()), key: "nope")).Status);
        // the JulOS door is not for sessions: a signed-in person is no key
        var person = await h.PersonAsync(OldInstall.MemberId);
        using var visit = await person.GetAsync(ToolPaths.Proposals);
        Assert.NotEqual(HttpStatusCode.OK, visit.StatusCode);
    }
}
