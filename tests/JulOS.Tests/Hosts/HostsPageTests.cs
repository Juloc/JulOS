using Base.Accounts;
using Base.Data;
using System.Net;
using JulOS.Hosts;

namespace JulOS.Tests.Hosts;

/// <summary>The pages of the machines (step 6a, docs/HOSTS.md) through the real host: a person sees and changes only their own machines, the cap of 20, the code that is shown once and kept only as a hash.</summary>
public class HostsPageTests
{
    [Fact]
    public async Task A_person_sees_only_their_own_machines_and_nobody_reaches_another_s_by_its_id()
    {
        await using var h = await HostsHost.StartAsync();
        var mine = await h.AddHostAsync(h.Alice.Id, "Alice Desktop");
        var theirs = await h.AddHostAsync(h.Bob.Id, "Bob Server");
        await h.AddAgentAsync(h.Bob.Id, theirs);

        var list = await h.GetAsync("/hosts", h.Alice);
        Assert.Equal(HttpStatusCode.OK, list.Status);
        Assert.Contains("Alice Desktop", list.Html);
        Assert.DoesNotContain("Bob Server", list.Html);

        foreach (var path in new[] { $"/hosts/{theirs}", $"/hosts/{theirs}/rename", $"/hosts/{theirs}/delete", $"/hosts/{theirs}/pair", $"/hosts/{theirs}/agent/remove" })
            Assert.Equal(HttpStatusCode.NotFound, (await h.GetAsync(path, h.Alice)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await h.PostAsync($"/hosts/{theirs}/rename", h.Alice, ("name", "Mine now"))).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await h.PostAsync($"/hosts/{theirs}/delete", h.Alice)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await h.PostAsync($"/hosts/{theirs}/pair", h.Alice)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await h.PostAsync($"/hosts/{theirs}/agent/remove", h.Alice)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await h.PostAsync($"/hosts/{theirs}", h.Alice, ("do", "auto_on"))).Status);

        // nothing of Bob's changed
        Assert.Equal("Bob Server", await h.Kit.Data.ScalarAsync<string>("select name from hosts where id = $1", CancellationToken.None, theirs));
        Assert.Equal(1, await h.CountAsync("agents", h.Bob.Id));
        Assert.Equal(0, await h.CountAsync("agent_codes"));
        Assert.False(await h.Kit.Data.ScalarAsync<bool>("select auto_update from agents where host_id = $1", CancellationToken.None, theirs));
        Assert.Equal(HttpStatusCode.OK, (await h.GetAsync($"/hosts/{mine}", h.Alice)).Status);
        Assert.NotEqual(HttpStatusCode.OK, (await h.GetAsync("/hosts", null)).Status);          // without a session there is no list
    }

    [Fact]
    public async Task The_search_of_the_start_menu_finds_only_the_person_s_own_machines()
    {
        await using var h = await HostsHost.StartAsync();
        var mine = await h.AddHostAsync(h.Alice.Id, "Alice Desktop");
        var theirs = await h.AddHostAsync(h.Bob.Id, "Bob Desktop");
        var found = (await h.GetAsync("/desk/search?q=desktop", h.Alice)).Html;
        Assert.Contains("/hosts/" + mine.ToString("D"), found);
        Assert.DoesNotContain(theirs.ToString("D"), found);
        Assert.DoesNotContain("Bob Desktop", found);
        Assert.DoesNotContain(mine.ToString("D"), (await h.GetAsync("/desk/search?q=printer", h.Alice)).Html);
    }

    [Fact]
    public async Task A_machine_is_added_renamed_and_deleted_and_a_wrong_name_is_named_in_its_field()
    {
        await using var h = await HostsHost.StartAsync();
        var added = await h.PostAsync("/hosts/new", h.Alice, ("name", "  Test Laptop "));
        Assert.Equal(HttpStatusCode.OK, added.Status);        // one step: the answer is the page with the codes and the command
        Assert.NotEmpty(HostsHost.CodeIn(added.Html));
        Assert.Contains("--code-host ", added.Html.Replace("<wbr>", ""));          // the base breaks a long line at marks that are never copied
        var id = await h.Kit.Data.ScalarAsync<Guid>("select id from hosts where user_id = $1", CancellationToken.None, h.Alice.Id);
        Assert.Equal("Test Laptop", await h.Kit.Data.ScalarAsync<string>("select name from hosts where id = $1", CancellationToken.None, id));

        var bad = await h.PostAsync("/hosts/new", h.Alice, ("name", new string('x', 61)));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.Status);
        Assert.Contains("At most 60 characters", bad.Html);
        Assert.Equal(1, await h.CountAsync("hosts", h.Alice.Id));
        Assert.Contains("At most 60 characters", (await h.PostAsync("/hosts/new", h.Alice, ("name", "  "))).Html);

        Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync($"/hosts/{id}/rename", h.Alice, ("name", "Test Renamed"))).Status);
        Assert.Contains("Test Renamed", (await h.GetAsync("/hosts", h.Alice)).Html);
        Assert.Contains("At most 60 characters", (await h.PostAsync($"/hosts/{id}/rename", h.Alice, ("name", ""))).Html);

        Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync($"/hosts/{id}/delete", h.Alice)).Status);
        Assert.Equal(0, await h.CountAsync("hosts", h.Alice.Id));
    }

    [Fact]
    public async Task A_person_may_have_twenty_machines_and_the_twenty_first_is_refused_with_a_text()
    {
        await using var h = await HostsHost.StartAsync();
        // the add answers with the codes (200); past 10 codes a minute it still adds and leads to the pair page (303), where the code can be made later
        for (var i = 1; i <= 20; i++) Assert.Contains((await h.PostAsync("/hosts/new", h.Alice, ("name", "Machine " + i))).Status, new[] { HttpStatusCode.OK, HttpStatusCode.SeeOther });
        var over = await h.PostAsync("/hosts/new", h.Alice, ("name", "Machine 21"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, over.Status);
        Assert.Contains("as many machines as you may have", over.Html);
        Assert.Equal(20, await h.CountAsync("hosts", h.Alice.Id));
        // the cap is per person: another person still adds one
        Assert.Equal(HttpStatusCode.OK, (await h.PostAsync("/hosts/new", h.Bob, ("name", "Bob's first"))).Status);
        // the list has no add button once the cap is reached
        Assert.DoesNotContain("href=\"/hosts/new\"", (await h.GetAsync("/hosts", h.Alice)).Html);
    }

    [Fact]
    public async Task The_code_is_shown_once_after_the_post_and_only_its_hash_is_kept()
    {
        await using var h = await HostsHost.StartAsync();
        var host = await h.AddHostAsync(h.Alice.Id, "Test Desktop");

        var visit = await h.GetAsync($"/hosts/{host}/pair", h.Alice);
        Assert.Equal(HttpStatusCode.OK, visit.Status);
        Assert.Equal("", HostsHost.CodeIn(visit.Html));                       // a visit shows no code
        var made = await h.PostAsync($"/hosts/{host}/pair", h.Alice);
        Assert.Equal(HttpStatusCode.OK, made.Status);
        var code = HostsHost.CodeIn(made.Html);
        Assert.NotEmpty(code);
        Assert.Contains($"--code-host {code}", made.Html.Replace("<wbr>", ""));
        Assert.Matches("--code-desktop [A-Z2-7]{5}-[A-Z2-7]{5}", made.Html.Replace("<wbr>", ""));          // the second code is for the session agent of a machine with a desktop
        Assert.Contains("curl -fsSL http://localhost/agent-files/install-agent.sh -o julos-install-agent.sh &amp;&amp; sudo sh julos-install-agent.sh", made.Html.Replace("<wbr>", ""));
        Assert.Equal("", HostsHost.CodeIn((await h.GetAsync($"/hosts/{host}/pair", h.Alice)).Html));     // gone after the answer

        Assert.Equal(new[] { "desktop", "host" }, await h.Kit.Data.QueryAsync("select role from agent_codes where host_id = $1 order by role", r => r.GetString(0), CancellationToken.None, host));
        var row = await h.Kit.Data.ScalarAsync<string>("select code_hash from agent_codes where host_id = $1 and role = 'host'", CancellationToken.None, host);
        Assert.Equal(AgentCredentials.HashCode(code), row);
        Assert.DoesNotContain(code.Replace("-", ""), row, StringComparison.OrdinalIgnoreCase);
        Assert.Equal(h.Clock.GetUtcNow().UtcDateTime.AddMinutes(10), (await h.Kit.Data.ScalarAsync<DateTime>("select expires_at from agent_codes where host_id = $1", CancellationToken.None, host)));

        // a newer code ends the older one
        var second = HostsHost.CodeIn((await h.PostAsync($"/hosts/{host}/pair", h.Alice)).Html);
        Assert.NotEqual(code, second);
        Assert.Equal(2, await h.CountAsync("agent_codes"));          // the two codes of the newest pairing; those of the first one are gone
        Assert.Equal(HttpStatusCode.BadRequest, (await h.EnrolAsync(code)).Status);
    }

    [Fact]
    public async Task Pairing_exchanges_the_code_once_for_a_token_that_is_kept_only_as_a_hash_and_a_code_runs_out()
    {
        await using var h = await HostsHost.StartAsync();
        var host = await h.AddHostAsync(h.Alice.Id, "Test Desktop");
        var code = HostsHost.CodeIn((await h.PostAsync($"/hosts/{host}/pair", h.Alice)).Html);

        var (status, body) = await h.EnrolAsync(code.ToLowerInvariant().Replace("-", " "));          // the code as a person may type it
        Assert.Equal(HttpStatusCode.OK, status);
        var token = body.GetProperty("token").GetString()!;
        Assert.StartsWith("jat_", token);
        Assert.Equal(host, body.GetProperty("host").GetGuid());
        Assert.Equal(AgentCredentials.HashToken(token), await h.Kit.Data.ScalarAsync<string>("select token_hash from agents where host_id = $1", CancellationToken.None, host));
        Assert.Equal(0, await h.Kit.Data.ScalarAsync<long>("select count(*) from agents where token_hash = $1", CancellationToken.None, token));       // the token itself is nowhere
        Assert.Equal("test-machine", await h.Kit.Data.ScalarAsync<string>("select hostname from hosts where id = $1", CancellationToken.None, host));
        Assert.Equal(1, await h.CountAsync("agent_codes"));          // the code of the other role is still open

        // once only
        var again = await h.EnrolAsync(code);
        Assert.Equal(HttpStatusCode.BadRequest, again.Status);
        Assert.True(again.Body.TryGetProperty("error", out _));
        // a code of an old minute is no good
        var late = HostsHost.CodeIn((await h.PostAsync($"/hosts/{host}/pair", h.Alice)).Html);
        h.Clock.Advance(TimeSpan.FromMinutes(11));
        Assert.Equal(HttpStatusCode.BadRequest, (await h.EnrolAsync(late)).Status);
        Assert.Equal(AgentCredentials.HashToken(token), await h.Kit.Data.ScalarAsync<string>("select token_hash from agents where host_id = $1", CancellationToken.None, host));
        // nonsense is refused without reading the database
        Assert.Equal(HttpStatusCode.BadRequest, (await h.EnrolAsync("nonsense")).Status);
    }

    [Fact]
    public async Task The_enrolment_asks_for_few_tries_per_address()
    {
        await using var h = await HostsHost.StartAsync();
        for (var i = 0; i < 10; i++) Assert.Equal(HttpStatusCode.BadRequest, (await h.EnrolAsync("AAAAA-BBBBB")).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await h.EnrolAsync("AAAAA-BBBBB")).Status);
    }

    [Fact]
    public async Task The_refusals_of_the_agent_doors_are_in_English_whatever_the_language_of_the_machine()
    {
        await using var h = await HostsHost.StartAsync();
        var wrong = await h.EnrolAsync("AAAAA-BBBBB");
        Assert.Equal(HttpStatusCode.BadRequest, wrong.Status);
        Assert.Equal("The code is not valid or has expired.", wrong.Body.GetProperty("error").GetString());
        Assert.Equal("The code is not valid or has expired.", (await h.EnrolAsync("nonsense")).Body.GetProperty("error").GetString());
        Assert.Equal("Not signed in.", AgentRefusals.Unknown.Message);
        Assert.Equal(("bad_code", "unauthorized"), (AgentRefusals.BadCode.Code, AgentRefusals.Unknown.Code));
    }

    [Fact]
    public async Task The_enrolment_counts_its_tries_by_the_address_key_of_the_base_so_a_new_address_in_the_same_prefix_or_a_mapped_one_is_no_fresh_count()
    {
        await using var h = await HostsHost.StartAsync();
        for (var i = 1; i <= 10; i++) Assert.Equal(HttpStatusCode.BadRequest, (await h.EnrolAsync("AAAAA-BBBBB", from: $"2001:db8:1:2::{i:x}")).Status);          // ten addresses of one /64
        Assert.Equal(HttpStatusCode.TooManyRequests, (await h.EnrolAsync("AAAAA-BBBBB", from: "2001:db8:1:2::ff")).Status);
        Assert.Equal(HttpStatusCode.BadRequest, (await h.EnrolAsync("AAAAA-BBBBB", from: "2001:db8:1:3::1")).Status);          // another prefix is another caller
        for (var i = 0; i < 10; i++) Assert.Equal(HttpStatusCode.BadRequest, (await h.EnrolAsync("AAAAA-BBBBB", from: "192.0.2.7")).Status);
        Assert.Equal(HttpStatusCode.TooManyRequests, (await h.EnrolAsync("AAAAA-BBBBB", from: "::ffff:192.0.2.7")).Status);          // the same IPv4 address, written the other way
    }

    [Fact]
    public async Task The_dialogs_opened_from_the_page_of_a_machine_return_to_it_and_those_opened_from_the_list_return_to_the_list()
    {
        await using var h = await HostsHost.StartAsync();
        var host = await h.AddHostAsync(h.Alice.Id, "Test Desktop");
        await h.AddAgentAsync(h.Alice.Id, host);
        var page = (await h.GetAsync($"/hosts/{host}", h.Alice)).Html;
        foreach (var step in new[] { "pair", "rename", "delete" }) Assert.Contains($"/hosts/{host}/{step}?from=host", page);
        Assert.DoesNotContain("from=host", (await h.GetAsync("/hosts", h.Alice)).Html);          // the list links them plainly

        // rename: saved from the machine's page it lands there, from the list on the list; a foreign word is no address
        var form = (await h.GetAsync($"/hosts/{host}/rename?from=host", h.Alice)).Html;
        Assert.Contains($"/hosts/{host}/rename?from=host", form);
        Assert.Contains($"href=\"/hosts/{host}\"", form);
        Assert.Equal($"/hosts/{host}", (await h.PostAsync($"/hosts/{host}/rename?from=host", h.Alice, ("name", "First"))).Location);
        Assert.Equal("/hosts", (await h.PostAsync($"/hosts/{host}/rename", h.Alice, ("name", "Second"))).Location);
        Assert.Equal("/hosts", (await h.PostAsync($"/hosts/{host}/rename?from=https://evil.example.com", h.Alice, ("name", "Third"))).Location);

        // pair and delete: the way back of the question
        var pair = (await h.GetAsync($"/hosts/{host}/pair?from=host", h.Alice)).Html;
        Assert.Contains($"/hosts/{host}/pair?from=host", pair);
        Assert.Contains($"href=\"/hosts/{host}\"", pair);
        Assert.Contains($"href=\"/hosts/{host}\"", (await h.GetAsync($"/hosts/{host}/delete?from=host", h.Alice)).Html);
        // deleting ends at the list in every case: the machine is gone
        Assert.Equal("/hosts", (await h.PostAsync($"/hosts/{host}/delete?from=host", h.Alice)).Location);
    }

    [Fact]
    public async Task A_post_with_a_missing_or_unknown_step_is_refused_and_says_nothing_was_saved()
    {
        await using var h = await HostsHost.StartAsync();
        var host = await h.AddHostAsync(h.Alice.Id, "Test Desktop");
        await h.AddAgentAsync(h.Alice.Id, host);
        foreach (var post in new[] { await h.PostAsync($"/hosts/{host}", h.Alice), await h.PostAsync($"/hosts/{host}", h.Alice, ("do", "nothing")) })
        {
            Assert.Equal(HttpStatusCode.UnprocessableEntity, post.Status);
            Assert.Null(post.Location);
            Assert.Contains("This step is not known", post.Html);
            Assert.DoesNotContain(">Saved", post.Html);          // the hint itself; the word also stands in an attribute of the form that saves at once
        }
        Assert.Equal(HttpStatusCode.NotFound, (await h.PostAsync($"/hosts/{Guid.NewGuid()}", h.Alice, ("do", "nothing"))).Status);          // still only the person's own machine
    }

    [Fact]
    public async Task The_role_line_says_answered_by_the_older_agent_only_for_a_legacy_row_and_not_for_a_new_agent_that_only_says_the_word()
    {
        await using var h = await HostsHost.StartAsync();
        var fresh = await h.AddHostAsync(h.Alice.Id, "Fresh");
        await h.AddAgentAsync(h.Alice.Id, fresh, "0.14.0", "linux-x11", "desktop", legacy: false);
        var old = await h.AddHostAsync(h.Alice.Id, "Old");
        await h.AddAgentAsync(h.Alice.Id, old, "0.13.0", "linux-x11", "desktop", legacy: true);
        await h.Kit.Data.ExecAsync("update agents set caps = '{desktop,host,sysinfo}'", CancellationToken.None);          // both say they can answer the host requests
        var newPage = (await h.GetAsync($"/hosts/{fresh}", h.Alice)).Html;
        Assert.DoesNotContain("older single agent", newPage);          // the routing refuses it: the host line is not set up
        Assert.Contains("Not set up", newPage);
        Assert.Contains("older single agent", (await h.GetAsync($"/hosts/{old}", h.Alice)).Html);
    }

    [Fact]
    public async Task The_page_of_a_machine_shows_the_agent_and_its_steps_and_the_switch_is_kept_per_person()
    {
        await using var h = await HostsHost.StartAsync();
        var host = await h.AddHostAsync(h.Alice.Id, "Test Desktop");
        var none = await h.GetAsync($"/hosts/{host}", h.Alice);
        Assert.Contains("No agent is paired", none.Html);
        await h.AddAgentAsync(h.Alice.Id, host, version: "0.7.0");
        var page = await h.GetAsync($"/hosts/{host}", h.Alice);
        Assert.Contains("Offline", page.Html);
        Assert.Contains("Update by itself", page.Html);
        Assert.Contains("behind the version this server ships", page.Html);

        Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync($"/hosts/{host}", h.Alice, ("do", "auto_on"))).Status);
        Assert.True(await h.Kit.Data.ScalarAsync<bool>("select auto_update from agents where host_id = $1", CancellationToken.None, host));
        Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync($"/hosts/{host}", h.Alice, ("do", "auto_off"))).Status);
        Assert.False(await h.Kit.Data.ScalarAsync<bool>("select auto_update from agents where host_id = $1", CancellationToken.None, host));
        // an update of an agent that is not connected says so
        var update = await h.PostAsync($"/hosts/{host}", h.Alice, ("do", "update"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, update.Status);
        Assert.Contains("not connected", update.Html);

        // the agent is removed: the token is gone
        Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync($"/hosts/{host}/agent/remove", h.Alice)).Status);
        Assert.Equal(0, await h.CountAsync("agents"));
        Assert.Equal(1, await h.CountAsync("hosts", h.Alice.Id));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, (await h.PostAsync($"/hosts/{host}/agent/remove", h.Alice)).Status);
    }

    [Fact]
    public async Task The_agent_section_shows_a_line_for_the_system_service_and_one_for_the_session_and_says_when_a_role_has_no_agent()
    {
        await using var h = await HostsHost.StartAsync();
        var host = await h.AddHostAsync(h.Alice.Id, "Test Desktop");
        await h.AddAgentAsync(h.Alice.Id, host, "0.14.0", "linux-host", "host");
        var one = (await h.GetAsync($"/hosts/{host}", h.Alice)).Html;
        Assert.Contains("0.14.0", one);
        Assert.Contains("Not set up", one);          // the Desktop line: no session agent yet
        await h.AddAgentAsync(h.Alice.Id, host, "0.13.7", "linux-x11", "desktop");
        var two = (await h.GetAsync($"/hosts/{host}", h.Alice)).Html;
        Assert.Contains("0.14.0", two);
        Assert.Contains("0.13.7", two);
        Assert.DoesNotContain("Not set up", two);
        Assert.Contains("Test Desktop", (await h.GetAsync("/hosts", h.Alice)).Html);          // the list still shows the machine as one
    }
}
