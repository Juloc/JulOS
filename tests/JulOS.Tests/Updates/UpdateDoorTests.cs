using System.Net;
using System.Text.Json;
using Base.Data;
using JulOS.Hosts;
using JulOS.Hub;
using JulOS.Links;
using JulOS.Store;
using JulOS.Tests.Import;
using JulOS.Tests.Store;
using JulOS.Updates;
using Microsoft.AspNetCore.Routing;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Updates;

/// <summary>The updates door (docs/UPDATES-DOOR.md): the scope, the person, who sees and starts what, the shape of the three answers, the worker that fills the list and follows the jobs, and the notices once per version.</summary>
public class UpdateDoorTests
{
    private static readonly string Owner = OldInstall.OwnerSub.ToString(), Member = OldInstall.MemberSub.ToString(), Guest = OldInstall.GuestSub.ToString();

    private static string[] Ids(JsonElement body) => [.. body.GetProperty("items").EnumerateArray().Select(i => i.GetProperty("id").GetString()!)];

    private static List<(string, string)> Mapped(IServiceProvider services) =>
        [.. services.GetRequiredService<EndpointDataSource>().Endpoints.OfType<RouteEndpoint>().Where(e => e.RoutePattern.RawText is { } t && t.StartsWith(UpdatePaths.Prefix))
            .SelectMany(e => (e.Metadata.GetMetadata<HttpMethodMetadata>()?.HttpMethods ?? ["*"]).Select(m => (m, e.RoutePattern.RawText!))).OrderBy(d => d.Item2).ThenBy(d => d.Item1)];

    [Fact]
    public async Task The_list_of_the_doors_is_what_the_host_maps_and_the_scope_is_offered_to_the_owner_alone_with_its_texts()
    {
        await using var h = await UpdatesHost.StartAsync();
        Assert.Equal([.. UpdatePaths.Doors.Select(d => (d.Method, d.Path)).OrderBy(d => d.Path).ThenBy(d => d.Method)], Mapped(h.Services));
        Assert.Contains(JulOSHost.Options.Doors, d => d.Prefix == UpdatePaths.Prefix);
        Assert.Contains(LinkRules.Scopes, s => s.Key == "updates" && s.TextKey == "connect.scope.updates");
        Assert.Contains("updates", LinkRules.Offered);
        Assert.True(LinkRules.IsOwnerOnly("updates"));
        Assert.True(StoreRules.IsStrong("updates"));
    }

    [Fact]
    public async Task The_door_refuses_without_the_key_of_an_app_with_the_scope_updates()
    {
        await using var h = await UpdatesHost.StartAsync();
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.SendAsync(HttpMethod.Get, UpdatePaths.Prefix, null, Owner)).Status);
        Assert.Equal(HttpStatusCode.Unauthorized, (await h.ListAsync(Owner, key: "wrong")).Status);
        Assert.True((await h.ListAsync(Owner, key: h.KeyOther)).Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);          // the key of another right does not open it
        Assert.True((await h.StartUpdateAsync(Owner, "julos", key: h.KeyOther)).Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
        Assert.True((await h.JobAsync(Owner, Guid.NewGuid().ToString(), key: h.KeyOther)).Status is HttpStatusCode.Unauthorized or HttpStatusCode.Forbidden);
        Assert.Equal(HttpStatusCode.OK, (await h.ListAsync(Owner)).Status);
        // the person: unknown, malformed, missing, or without a role in the calling app are one answer
        foreach (var sub in new[] { Guid.NewGuid().ToString(), "not-a-sub", Guest, null })
        {
            var no = await h.ListAsync(sub);
            Assert.Equal((HttpStatusCode.NotFound, "unknown_person"), (no.Status, no.Code));
        }
        Assert.Equal("unknown_person", (await h.StartUpdateAsync(Guest, "julos")).Code);
        Assert.Equal("unknown_person", (await h.JobAsync(Guest, Guid.NewGuid().ToString())).Code);
    }

    [Fact]
    public async Task The_owner_sees_all_the_updates_another_person_only_the_agents_of_their_own_machines()
    {
        await using var h = await UpdatesHost.StartAsync();
        h.Install("todo", "1.0.0");          // the catalog has 1.3.1
        h.Install("notes", "0.4.0");         // current
        var tooOld = Guid.NewGuid();
        await h.Data.ExecAsync("insert into hosts (id, user_id, name) values ($1, $2, 'Old Box')", CancellationToken.None, tooOld, OldInstall.OwnerId);
        await h.AddAgentAsync(tooOld, OldInstall.OwnerId, "0.3.0");          // too old to take the order: no item
        await h.RefreshAsync();

        var owner = await h.ListAsync(Owner);
        Assert.Equal(HttpStatusCode.OK, owner.Status);
        Assert.Equal(new[] { $"agent:{h.MemberHost:D}", $"agent:{h.OwnerHost:D}", $"agent:{h.GuestHost:D}", "app:todo" }.Order(), Ids(owner.Body).Order());
        var member = await h.ListAsync(Member);
        Assert.Equal([$"agent:{h.MemberHost:D}"], Ids(member.Body));          // not the owner's, not the guest's, not the apps
        Assert.DoesNotContain("Owner Desktop", member.Raw);
        Assert.DoesNotContain("todo", member.Raw);
        Assert.DoesNotContain(h.OwnerHost.ToString("D"), member.Raw);
        // a person without a machine behind the shipped file sees an empty list, not a refusal
        await h.Data.ExecAsync("update agents set version = '0.9.0' where host_id = $1", CancellationToken.None, h.MemberHost);
        await h.RefreshAsync();
        Assert.Empty((await h.ListAsync(Member)).Body.GetProperty("items").EnumerateArray());
    }

    [Fact]
    public async Task A_start_writes_one_history_line_and_refused_starts_write_one_per_key_and_reason_an_hour()
    {
        await using var h = await UpdatesHost.StartAsync();
        h.Install("todo", "1.0.0");
        await h.RefreshAsync();
        Task<long> Lines(string evt, string like) => h.Data.ScalarAsync<long>("select count(*) from account_audit where event = $1 and coalesce(detail, '') like $2", CancellationToken.None, evt, like);
        Assert.Equal(HttpStatusCode.OK, (await h.StartUpdateAsync(Owner, "app:todo")).Status);
        Assert.Equal(1, await Lines("updates.start", "Todo (app:todo) from 1.0.0 to 1.3.1, app=https://rechner.example.com"));
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from account_audit where event = 'updates.start' and user_id = $1", CancellationToken.None, OldInstall.OwnerId));
        for (var i = 0; i < 3; i++)
        {
            await h.StartUpdateAsync(Guid.NewGuid().ToString(), "app:todo");          // unknown person
            await h.StartUpdateAsync(Member, "app:todo");          // may not see it
            await h.StartUpdateAsync(Owner, "app:todo", key: h.KeyOther);          // no right
        }
        Assert.Equal(1, await Lines("updates.refused", "unknown person%"));
        Assert.Equal(1, await Lines("updates.refused", "no right to start%"));
        Assert.Equal(1, await Lines("updates.refused", "the key has no right updates, app=https://other.example.com"));
        h.Clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));
        await h.StartUpdateAsync(Guid.NewGuid().ToString(), "app:todo");
        Assert.Equal(2, await Lines("updates.refused", "unknown person%"));
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from account_audit a where a::text like '%' || $1 || '%' or a::text like '%' || $2 || '%'", CancellationToken.None, h.Key, Member));
    }

    [Fact]
    public async Task A_key_may_ask_thirty_starts_an_hour_and_is_then_told_to_wait()
    {
        await using var h = await UpdatesHost.StartAsync();
        for (var i = 0; i < UpdatePaths.StartsPerHour; i++) Assert.Equal(HttpStatusCode.NotFound, (await h.StartUpdateAsync(Owner, "app:nothing")).Status);
        using var request = new HttpRequestMessage(HttpMethod.Post, UpdatePaths.Start) { Content = new StringContent("{\"id\":\"app:nothing\"}") };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + h.Key);
        request.Headers.TryAddWithoutValidation(PersonSubs.Header, Owner);
        using var no = await h.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.TooManyRequests, no.StatusCode);
        Assert.InRange(no.Headers.RetryAfter!.Delta!.Value.TotalSeconds, 1, 3600);
        Assert.Equal(HttpStatusCode.OK, (await h.ListAsync(Owner)).Status);          // only the starts are counted
        h.Clock.Advance(TimeSpan.FromHours(1) + TimeSpan.FromSeconds(1));
        Assert.Equal(HttpStatusCode.NotFound, (await h.StartUpdateAsync(Owner, "app:nothing")).Status);
    }

    [Fact]
    public async Task The_list_has_the_shape_of_the_docs()
    {
        await using var h = await UpdatesHost.StartAsync();
        h.Install("todo", "1.0.0");
        await h.RefreshAsync();
        var body = (await h.ListAsync(Owner)).Body;
        Assert.Equal(["checkedAt", "items"], body.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(JsonValueKind.String, body.GetProperty("checkedAt").ValueKind);
        var todo = body.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == "app:todo");
        Assert.Equal(["app", "from", "id", "kind", "machine", "name", "restart", "security", "startable", "state", "to"], todo.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(("app", "todo", "Todo", "1.0.0", "1.3.1", "ready", "JulOS"), (todo.GetProperty("kind").GetString(), todo.GetProperty("app").GetString(), todo.GetProperty("name").GetString(), todo.GetProperty("from").GetString(), todo.GetProperty("to").GetString(), todo.GetProperty("state").GetString(), todo.GetProperty("machine").GetString()));
        var agent = body.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == $"agent:{h.MemberHost:D}");
        Assert.Equal(["from", "id", "kind", "machine", "machineId", "name", "restart", "security", "size", "startable", "state", "to"], agent.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(("agent", "Member Server", "0.7.1", "0.9.0", h.MemberHost), (agent.GetProperty("kind").GetString(), agent.GetProperty("machine").GetString(), agent.GetProperty("from").GetString(), agent.GetProperty("to").GetString(), agent.GetProperty("machineId").GetGuid()));
        Assert.True(agent.GetProperty("size").GetInt64() > 0);
    }

    [Fact]
    public async Task A_request_reads_only_what_is_stored_and_a_docker_app_that_does_not_answer_keeps_the_app_rows()
    {
        await using var h = await UpdatesHost.StartAsync();
        h.Install("todo", "1.0.0");
        await h.RefreshAsync();
        h.Docker.Requests.Clear();
        Assert.Contains("app:todo", Ids((await h.ListAsync(Owner)).Body));
        Assert.Empty(h.Docker.Requests);          // the list is read from the table: no call to the docker app
        h.Docker.Reachable = false;
        await h.RefreshAsync();
        Assert.Contains("app:todo", Ids((await h.ListAsync(Owner)).Body));          // not reached: the rows stay
        h.Docker.Reachable = true;
        h.Install("todo", "1.3.1");          // now it runs the catalog's version
        await h.RefreshAsync();
        Assert.DoesNotContain("app:todo", Ids((await h.ListAsync(Owner)).Body));
    }

    [Fact]
    public async Task JulOS_itself_and_a_system_app_cannot_be_started_yet_and_what_is_not_visible_is_not_found()
    {
        await using var h = await UpdatesHost.StartAsync();
        h.Docker.Catalog.Add(("julos", "JulOS", "1.0.2", false, "home", 0, null));
        h.Docker.SystemApps.Add("julos");
        h.Install("julos", "1.0.1");
        await h.RefreshAsync();
        Assert.Contains("julos", Ids((await h.ListAsync(Owner)).Body));
        Assert.False((await h.ListAsync(Owner)).Body.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == "julos").GetProperty("startable").GetBoolean());
        var yet = await h.StartUpdateAsync(Owner, "julos");
        Assert.Equal((HttpStatusCode.Conflict, "not_yet"), (yet.Status, yet.Code));
        Assert.DoesNotContain(h.Docker.Requests, r => r.Path.EndsWith("/installs"));
        foreach (var (sub, id) in new[] { (Member, "julos"), (Member, $"agent:{h.OwnerHost:D}"), (Owner, "app:nothing"), (Owner, "") })
            Assert.Equal((HttpStatusCode.NotFound, "not_found"), ((await h.StartUpdateAsync(sub, id)).Status, (await h.StartUpdateAsync(sub, id)).Code));
        Assert.Equal((HttpStatusCode.BadRequest, "bad_request"), ((await h.SendAsync(HttpMethod.Post, UpdatePaths.Start, h.Key, Owner, "[]")).Status, (await h.SendAsync(HttpMethod.Post, UpdatePaths.Start, h.Key, Owner, "[]")).Code));
        Assert.Equal(HttpStatusCode.BadRequest, (await h.SendAsync(HttpMethod.Post, UpdatePaths.Start, h.Key, Owner, "not json")).Status);
    }

    [Fact]
    public async Task An_agent_that_is_not_connected_cannot_be_updated_by_the_door()
    {
        await using var h = await UpdatesHost.StartAsync();
        await h.RefreshAsync();
        var no = await h.StartUpdateAsync(Member, $"agent:{h.MemberHost:D}");
        Assert.Equal((HttpStatusCode.BadGateway, "unreachable"), (no.Status, no.Code));
        Assert.Equal("ready", (await h.ListAsync(Member)).Body.GetProperty("items")[0].GetProperty("state").GetString());          // nothing was started
    }

    [Fact]
    public async Task An_app_update_is_a_reinstall_with_five_steps_followed_by_the_worker_and_ends_with_one_notice()
    {
        await using var h = await UpdatesHost.StartAsync();
        h.Install("todo", "1.0.0");
        await h.RefreshAsync();
        var started = await h.StartUpdateAsync(Owner, "app:todo");
        Assert.Equal(HttpStatusCode.OK, started.Status);
        Assert.Equal(["jobId"], started.Body.EnumerateObject().Select(p => p.Name));
        var job = started.Body.GetProperty("jobId").GetString()!;
        var sent = h.Docker.Requests.Last(r => r.Path.EndsWith("/installs"));
        Assert.Equal(("todo", true), (sent.Body.GetProperty("app").GetString(), sent.Body.GetProperty("replace").GetBoolean()));
        Assert.False(sent.Body.TryGetProperty("hubLink", out _));

        var item = (await h.ListAsync(Owner)).Body.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == "app:todo");
        Assert.Equal(("running", job), (item.GetProperty("state").GetString(), item.GetProperty("jobId").GetString()));
        Assert.Equal("running", (await h.StartUpdateAsync(Owner, "app:todo")).Code);          // one at a time
        Assert.Equal("running", (await h.StartUpdateAsync(Owner, "app:todo")).Code is "running" ? "running" : "other");

        var first = (await h.JobAsync(Owner, job)).Body;
        Assert.Equal(["fraction", "id", "item", "outcome", "steps"], first.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(JsonValueKind.Null, first.GetProperty("outcome").ValueKind);
        Assert.Equal(["backup", "download", "install", "restart", "check"], first.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("key").GetString()));
        var step0 = first.GetProperty("steps")[0];
        Assert.Equal(["key", "lines", "startedAt", "state"], step0.EnumerateObject().Select(p => p.Name).Order());
        Assert.Equal(["key", "state", "text"], step0.GetProperty("lines")[0].EnumerateObject().Select(p => p.Name).Order());

        await h.Worker.FollowAsync(CancellationToken.None);          // the stand-in's job runs: catalog done, stack running
        var mid = (await h.JobAsync(Owner, job)).Body;
        Assert.Equal(["done", "done", "running", "wait", "wait"], mid.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("state").GetString()));
        Assert.Equal(JsonValueKind.Null, mid.GetProperty("outcome").ValueKind);
        Assert.Equal(0, await h.CountNoticesAsync(OldInstall.OwnerId, "update.done"));

        h.Docker.Jobs.Values.Single(j => j.Replace).Outcome = "ok";
        Assert.Equal(1, await h.Worker.FollowAsync(CancellationToken.None));
        var end = (await h.JobAsync(Owner, job)).Body;
        Assert.Equal(["done", "done", "done", "done", "done"], end.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("state").GetString()));
        Assert.Equal(("done", "ok", 1.0), (end.GetProperty("outcome").GetString(), end.GetProperty("code").GetString(), end.GetProperty("fraction").GetDouble()));
        Assert.Equal("done", (await h.ListAsync(Owner)).Body.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == "app:todo").GetProperty("state").GetString());

        await h.Worker.NoticesAsync(CancellationToken.None);
        await h.Worker.NoticesAsync(CancellationToken.None);          // a second round sends nothing again
        Assert.Equal(1, await h.CountNoticesAsync(OldInstall.OwnerId, "update.done"));
        Assert.Equal(0, await h.CountNoticesAsync(OldInstall.OwnerId, "update.put_back"));
    }

    [Fact]
    public async Task A_finished_item_is_not_started_again_until_a_newer_version_waits()
    {
        await using var h = await UpdatesHost.StartAsync();
        h.Install("todo", "1.0.0");
        await h.RefreshAsync();
        var job = (await h.StartUpdateAsync(Owner, "app:todo")).Body.GetProperty("jobId").GetString()!;
        h.Docker.Jobs.Values.Single(j => j.Replace).Outcome = "ok";
        await h.Worker.FollowAsync(CancellationToken.None);
        int Orders() => h.Docker.Requests.Count(r => r.Path.EndsWith("/installs"));
        async Task<JsonElement> Item() => (await h.ListAsync(Owner)).Body.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == "app:todo");
        // the list is read anew and the docker app still says the old version runs: still finished, the same job, no second order
        for (var i = 0; i < 2; i++)
        {
            var again = await h.StartUpdateAsync(Owner, "app:todo");
            Assert.Equal((HttpStatusCode.OK, job), (again.Status, again.Body.GetProperty("jobId").GetString()));
            await h.RefreshAsync();
            var item = await Item();
            Assert.Equal(("done", false), (item.GetProperty("state").GetString(), item.GetProperty("startable").GetBoolean()));
        }
        Assert.Equal(1, Orders());
        h.Docker.Catalog[0] = ("todo", "Todo", "1.4.0", false, "home", 0, null);
        await h.RefreshAsync();
        Assert.Equal("ready", (await Item()).GetProperty("state").GetString());
        Assert.NotEqual(job, (await h.StartUpdateAsync(Owner, "app:todo")).Body.GetProperty("jobId").GetString());
        Assert.Equal(2, Orders());
    }

    [Fact]
    public async Task A_docker_job_that_asks_says_so_with_the_page_of_JulOS_where_the_owner_answers()
    {
        await using var h = await UpdatesHost.StartAsync();
        h.Install("todo", "1.0.0");
        await h.RefreshAsync();
        var job = (await h.StartUpdateAsync(Owner, "app:todo")).Body.GetProperty("jobId").GetString()!;
        var remote = h.Docker.Jobs.Values.Single(j => j.Replace);
        remote.Question = "exceptions";
        await h.Worker.FollowAsync(CancellationToken.None);
        var body = (await h.JobAsync(Owner, job)).Body;
        Assert.Equal("asks", body.GetProperty("state").GetString());
        var url = new Uri(body.GetProperty("answerUrl").GetString()!);
        var item = (await h.ListAsync(Owner)).Body.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == "app:todo");
        Assert.Equal(("asks", url.ToString()), (item.GetProperty("state").GetString(), item.GetProperty("answerUrl").GetString()));
        // the page exists, the worker of the store has the job, and it shows the question's way to the docker app
        await h.Store.PollAsync();
        var page = await h.Store.GetAsync(url.AbsolutePath);
        Assert.Equal(HttpStatusCode.OK, page.Status);
        Assert.Contains(StoreHost.DockerOrigin + "/installs/" + remote.Id + "/answer", page.Html);
        remote.Question = null;
        await h.Worker.FollowAsync(CancellationToken.None);
        Assert.False((await h.JobAsync(Owner, job)).Body.TryGetProperty("state", out _));
    }

    [Fact]
    public async Task A_docker_app_that_no_longer_keeps_the_settings_at_that_very_read_gets_no_replace()
    {
        await using var h = await UpdatesHost.StartAsync();
        h.Install("todo", "1.0.0");
        h.Docker.Catalog[0] = ("todo", "Todo", "1.4.0", false, "home", 0, null);
        await h.RefreshAsync();          // listed while the word was there
        h.Docker.RenewKeeps = false;

        var no = await h.StartUpdateAsync(Owner, "app:todo");

        Assert.Equal((HttpStatusCode.Conflict, "changed"), (no.Status, no.Code));
        Assert.DoesNotContain(h.Docker.Requests, r => r.Path.EndsWith("/installs"));
        Assert.Equal(0L, await h.Data.ScalarAsync<long>("select count(*) from update_jobs", CancellationToken.None));
    }

    [Fact]
    public async Task A_start_for_another_version_than_the_list_names_is_refused_as_changed_and_the_list_is_made_again()
    {
        await using var h = await UpdatesHost.StartAsync();
        h.Install("todo", "1.0.0");
        await h.RefreshAsync();
        foreach (var (catalog, running) in new[] { ("1.4.0", "1.0.0"), ("1.2.0", "1.0.0"), ("1.3.1", "1.5.0") })          // newer, older, and what runs is ahead already
        {
            h.Docker.Catalog[0] = ("todo", "Todo", catalog, false, "home", 0, null);
            h.Install("todo", running);
            var no = await h.StartUpdateAsync(Owner, "app:todo");
            Assert.Equal((HttpStatusCode.Conflict, "changed"), (no.Status, no.Code));
        }
        Assert.DoesNotContain(h.Docker.Requests, r => r.Path.EndsWith("/installs"));
        Assert.Equal(0L, await h.Data.ScalarAsync<long>("select count(*) from update_jobs", CancellationToken.None));
        h.Docker.Catalog[0] = ("todo", "Todo", "1.4.0", false, "home", 0, null);
        h.Install("todo", "1.0.0");
        await h.Worker.RoundAsync(CancellationToken.None);          // the refusal asked for the list to be made again
        Assert.Equal("1.4.0", (await h.ListAsync(Owner)).Body.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == "app:todo").GetProperty("to").GetString());
    }

    [Fact]
    public async Task A_notice_for_a_starter_whose_account_is_gone_is_marked_and_dropped()
    {
        await using var h = await UpdatesHost.StartAsync();
        h.Install("todo", "1.0.0");
        await h.RefreshAsync();
        await h.StartUpdateAsync(Owner, "app:todo");
        h.Docker.Jobs.Values.Single(j => j.Replace).Outcome = "ok";
        await h.Worker.FollowAsync(CancellationToken.None);
        await h.Data.ExecAsync("update update_jobs set started_by = $1", CancellationToken.None, Guid.NewGuid());
        await h.Worker.NoticesAsync(CancellationToken.None);
        Assert.True(await h.Data.ScalarAsync<bool>("select noticed from update_jobs", CancellationToken.None));
        Assert.Equal(0L, await h.Data.ScalarAsync<long>("select count(*) from notifications where kind = 'update.done'", CancellationToken.None));
    }

    [Fact]
    public async Task A_rolled_back_update_is_put_back_with_its_notice_and_a_refusal_of_the_docker_app_starts_nothing()
    {
        await using var h = await UpdatesHost.StartAsync();
        h.Install("todo", "1.0.0");
        h.Install("notes", "0.1.0");
        await h.RefreshAsync();
        h.Docker.RefuseStart = "install_busy";
        var busy = await h.StartUpdateAsync(Owner, "app:todo");
        Assert.Equal((HttpStatusCode.Conflict, "install_busy"), (busy.Status, busy.Code));
        Assert.Equal("ready", (await h.ListAsync(Owner)).Body.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == "app:todo").GetProperty("state").GetString());
        h.Docker.RefuseStart = null;
        h.Docker.Reachable = false;
        Assert.Equal((HttpStatusCode.BadGateway, "docker_unreachable"), ((await h.StartUpdateAsync(Owner, "app:todo")).Status, (await h.StartUpdateAsync(Owner, "app:todo")).Code));
        h.Docker.Reachable = true;

        var job = (await h.StartUpdateAsync(Owner, "app:notes")).Body.GetProperty("jobId").GetString()!;
        h.Docker.Jobs.Values.Single(j => j.Replace).Outcome = "rolled_back";
        await h.Worker.FollowAsync(CancellationToken.None);
        var end = (await h.JobAsync(Owner, job)).Body;
        Assert.Equal(("put_back", "rolled_back"), (end.GetProperty("outcome").GetString(), end.GetProperty("code").GetString()));
        Assert.Contains("failed", end.GetProperty("steps").EnumerateArray().Select(s => s.GetProperty("state").GetString()));
        Assert.DoesNotContain("done", new[] { end.GetProperty("steps")[4].GetProperty("state").GetString() });          // never a false done
        await h.Worker.NoticesAsync(CancellationToken.None);
        Assert.Equal(1, await h.CountNoticesAsync(OldInstall.OwnerId, "update.put_back"));
        Assert.Equal(0, await h.CountNoticesAsync(OldInstall.OwnerId, "update.done"));
        Assert.Equal("put_back", (await h.ListAsync(Owner)).Body.GetProperty("items").EnumerateArray().Single(i => i.GetProperty("id").GetString() == "app:notes").GetProperty("state").GetString());
    }

    [Fact]
    public async Task A_job_is_seen_by_the_owner_and_by_nobody_else_but_an_agent_job_also_by_the_owner_of_that_machine()
    {
        await using var h = await UpdatesHost.StartAsync();
        h.Install("todo", "1.0.0");
        await h.RefreshAsync();
        var appJob = (await h.StartUpdateAsync(Owner, "app:todo")).Body.GetProperty("jobId").GetString()!;
        Assert.Equal(HttpStatusCode.OK, (await h.JobAsync(Owner, appJob)).Status);
        Assert.Equal((HttpStatusCode.NotFound, "not_found"), ((await h.JobAsync(Member, appJob)).Status, (await h.JobAsync(Member, appJob)).Code));
        Assert.Equal(HttpStatusCode.NotFound, (await h.JobAsync(Owner, Guid.NewGuid().ToString())).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await h.JobAsync(Owner, "not-a-guid")).Status);

        // an agent job as the worker keeps it (the order was taken): its machine's owner sees it, the owner of the centre too, another person not
        var agentJob = Guid.NewGuid();
        await h.Data.ExecAsync("insert into update_jobs (id, item_id, kind, host_id, user_id, name, to_version, from_version, started_by, steps, started_at, roles) values ($1, $2, 'agent', $3, $4, 'JulOS agent', '0.9.0', '0.7.1', $4, $5, now(), '{host}')",
            CancellationToken.None, agentJob, $"agent:{h.MemberHost:D}", h.MemberHost, OldInstall.MemberId, UpdateStore.StepsJson(UpdateSteps.FromAgent(UpdateSteps.AgentPhase.Ordered, null, DateTimeOffset.UtcNow).Steps));
        Assert.Equal(HttpStatusCode.OK, (await h.JobAsync(Member, agentJob.ToString())).Status);
        Assert.Equal(HttpStatusCode.OK, (await h.JobAsync(Owner, agentJob.ToString())).Status);
        await h.Data.ExecAsync("update update_jobs set user_id = $1 where id = $2", CancellationToken.None, OldInstall.OwnerId, agentJob);
        Assert.Equal(HttpStatusCode.NotFound, (await h.JobAsync(Member, agentJob.ToString())).Status);
    }

    [Fact]
    public async Task An_agent_that_does_not_come_back_in_time_is_a_failed_update_without_a_notice_and_one_that_does_is_done()
    {
        await using var h = await UpdatesHost.StartAsync();
        await h.RefreshAsync();
        var job = Guid.NewGuid();
        var item = $"agent:{h.MemberHost:D}";
        await h.Data.ExecAsync("insert into update_jobs (id, item_id, kind, host_id, user_id, name, to_version, from_version, started_by, steps, started_at, roles) values ($1, $2, 'agent', $3, $4, 'JulOS agent', '0.9.0', '0.7.1', $4, $5, $6, '{host}')",
            CancellationToken.None, job, item, h.MemberHost, OldInstall.MemberId, UpdateStore.StepsJson(UpdateSteps.FromAgent(UpdateSteps.AgentPhase.Ordered, null, h.Clock.GetUtcNow()).Steps), h.Clock.GetUtcNow());
        await h.Data.ExecAsync("update update_items set state = 'running', job_id = $2 where id = $1", CancellationToken.None, item, job);
        Assert.Equal(0, await h.Worker.FollowAsync(CancellationToken.None));          // not back yet, not long enough: nothing is said
        Assert.Equal("running", (await h.JobAsync(Member, job.ToString())).Body.GetProperty("steps")[3].GetProperty("state").GetString());
        h.Clock.Advance(UpdateWorker.AgentWait + TimeSpan.FromSeconds(1));
        Assert.Equal(1, await h.Worker.FollowAsync(CancellationToken.None));
        var end = (await h.JobAsync(Member, job.ToString())).Body;
        Assert.Equal(("failed", "no_reconnect"), (end.GetProperty("outcome").GetString(), end.GetProperty("code").GetString()));
        await h.Worker.NoticesAsync(CancellationToken.None);
        Assert.Equal(0, await h.CountNoticesAsync(OldInstall.MemberId, "update.done") + await h.CountNoticesAsync(OldInstall.MemberId, "update.put_back"));          // a failure is on the list, nobody is pushed
        Assert.Equal("failed", (await h.ListAsync(Member)).Body.GetProperty("items")[0].GetProperty("state").GetString());
    }

    [Fact]
    public async Task Available_is_announced_once_per_item_and_version_to_the_right_person()
    {
        await using var h = await UpdatesHost.StartAsync();
        h.Install("todo", "1.0.0");
        await h.RefreshAsync();
        await h.Worker.NoticesAsync(CancellationToken.None);
        // the owner hears of the app and of their own machine's agent; the member of theirs; the guest of theirs (the machine's person, not the owner of the centre)
        Assert.Equal(2, await h.CountNoticesAsync(OldInstall.OwnerId, "update.available"));
        Assert.Equal(1, await h.CountNoticesAsync(OldInstall.MemberId, "update.available"));
        Assert.Equal(1, await h.CountNoticesAsync(OldInstall.GuestId, "update.available"));
        // the same version again: no new notice, however often the list is made and the round runs
        for (var i = 0; i < 3; i++) { await h.RefreshAsync(); await h.Worker.NoticesAsync(CancellationToken.None); }
        Assert.Equal(2, await h.CountNoticesAsync(OldInstall.OwnerId, "update.available"));
        Assert.Equal(1, await h.CountNoticesAsync(OldInstall.MemberId, "update.available"));
        // a new version of the same app is a new notice
        h.Docker.Catalog[0] = ("todo", "Todo", "1.4.0", false, "home", 0, null);
        await h.RefreshAsync();
        await h.Worker.NoticesAsync(CancellationToken.None);
        Assert.Equal(2, await h.CountNoticesAsync(OldInstall.OwnerId, "update.available"));          // the newer version took the older one's place
        Assert.Equal(1, await h.CountNoticesAsync(OldInstall.MemberId, "update.available"));
        var text = await h.Data.ScalarAsync<string>("select title || ' | ' || body from notifications where user_id = $1 and kind = 'update.available' order by id desc limit 1", CancellationToken.None, OldInstall.OwnerId);
        Assert.Contains("Todo", text);
        Assert.Contains("1.4.0", text);
    }

    [Fact]
    public async Task The_order_goes_out_without_the_row_locked_and_keeps_its_job_when_the_caller_gives_up()
    {
        await using var h = await UpdatesHost.StartAsync();
        h.Install("todo", "1.0.0");
        await h.RefreshAsync();
        using var caller = new CancellationTokenSource();
        var free = false;
        h.Docker.OnInstall = async () =>
        {
            await h.Data.ExecAsync("select 1 from update_items where id = 'app:todo' for update nowait", CancellationToken.None);          // not locked while the docker app is asked
            free = true;
            await caller.CancelAsync();
            await Task.Delay(200);
        };
        using var request = new HttpRequestMessage(HttpMethod.Post, UpdatePaths.Start) { Content = new StringContent("{\"id\":\"app:todo\"}") };
        request.Headers.TryAddWithoutValidation("Authorization", "Bearer " + h.Key);
        request.Headers.TryAddWithoutValidation(PersonSubs.Header, Owner);
        try { await h.Client.SendAsync(request, caller.Token); } catch (OperationCanceledException) { }
        var sent = 0L;
        for (var i = 0; i < 50 && sent == 0; i++) { await Task.Delay(100); sent = await h.Data.ScalarAsync<long>("select count(*) from update_jobs where remote_id is not null and state = 'running'", CancellationToken.None); }
        Assert.True(free);
        Assert.Equal(1, sent);
    }

    [Fact]
    public async Task A_job_whose_order_never_went_out_fails_after_a_while()
    {
        await using var h = await UpdatesHost.StartAsync();
        await h.Data.ExecAsync("insert into update_jobs (id, item_id, kind, name, to_version, started_by, started_at) values ($1, 'app:todo', 'app', 'Todo', '1.3.1', $2, $3)", CancellationToken.None, Guid.NewGuid(), OldInstall.OwnerId, h.Clock.GetUtcNow());
        Assert.Equal(0, await h.Worker.FollowAsync(CancellationToken.None));
        h.Clock.Advance(UpdateWorker.UnsentWait + TimeSpan.FromSeconds(1));
        Assert.Equal(0, await h.Worker.FollowAsync(CancellationToken.None));          // the docker app is asked: the app does not run the version yet
        h.Clock.Advance(UpdateWorker.MaybeWait);
        Assert.Equal(1, await h.Worker.FollowAsync(CancellationToken.None));
        Assert.Equal("lost", await h.Data.ScalarAsync<string>("select outcome from update_jobs", CancellationToken.None));
    }

    [Fact]
    public async Task A_current_session_agent_says_nothing_about_the_system_agent_that_is_behind()
    {
        await using var h = await UpdatesHost.StartAsync();
        await h.Data.ExecAsync("insert into agents (host_id, user_id, token_hash, created_at, last_seen, version, platform, role) values ($1, $2, 'made-up-session-hash', now(), now(), '0.9.0', 'linux', 'desktop')", CancellationToken.None, h.MemberHost, OldInstall.MemberId);
        await h.RefreshAsync();
        var item = (await h.ListAsync(Member)).Body.GetProperty("items")[0];
        Assert.Equal("0.7.1", item.GetProperty("from").GetString());          // any agent behind lists the machine
        var links = h.Services.GetRequiredService<AgentLinks>();
        await using var session = await FakeAgent.ConnectAsync(links, h.MemberHost, OldInstall.MemberId, "desktop", "0.9.0");
        var job = Guid.NewGuid();
        await h.Data.ExecAsync("insert into update_jobs (id, item_id, kind, host_id, user_id, name, to_version, started_by, steps, started_at, roles) values ($1, $2, 'agent', $3, $4, 'JulOS agent', '0.9.0', $4, $5, $6, '{host}')",
            CancellationToken.None, job, $"agent:{h.MemberHost:D}", h.MemberHost, OldInstall.MemberId, UpdateStore.StepsJson(UpdateSteps.FromAgent(UpdateSteps.AgentPhase.Ordered, null, h.Clock.GetUtcNow()).Steps), h.Clock.GetUtcNow());
        Assert.Equal(0, await h.Worker.FollowAsync(CancellationToken.None));          // the session agent is current, the ordered system agent is not back: not done
        Assert.Equal("running", await h.Data.ScalarAsync<string>("select state from update_jobs where id = $1", CancellationToken.None, job));
        await using var system = await FakeAgent.ConnectAsync(links, h.MemberHost, OldInstall.MemberId, "host", "0.9.0");
        Assert.Equal(1, await h.Worker.FollowAsync(CancellationToken.None));
        Assert.Equal("done", await h.Data.ScalarAsync<string>("select state from update_jobs where id = $1", CancellationToken.None, job));
    }

    [Fact]
    public async Task A_behind_session_agent_that_is_offline_is_not_waited_for_the_update_is_done_when_the_ordered_one_returns()
    {
        await using var h = await UpdatesHost.StartAsync();
        await h.Data.ExecAsync("insert into agents (host_id, user_id, token_hash, created_at, last_seen, version, platform, role) values ($1, $2, 'made-up-session-hash', now(), now(), '0.7.1', 'linux', 'desktop')", CancellationToken.None, h.MemberHost, OldInstall.MemberId);
        await h.RefreshAsync();
        var links = h.Services.GetRequiredService<AgentLinks>();
        string job;
        await using (await FakeAgent.ConnectAsync(links, h.MemberHost, OldInstall.MemberId, "host", "0.7.1", takesUpdates: true))
        {
            var started = await h.StartUpdateAsync(Member, $"agent:{h.MemberHost:D}");
            Assert.Equal(HttpStatusCode.OK, started.Status);
            job = started.Body.GetProperty("jobId").GetString()!;
        }
        await using var back = await FakeAgent.ConnectAsync(links, h.MemberHost, OldInstall.MemberId, "host", "0.9.0");
        Assert.Equal(1, await h.Worker.FollowAsync(CancellationToken.None));
        Assert.Equal("done", (await h.JobAsync(Member, job)).Body.GetProperty("outcome").GetString());
    }

    [Fact]
    public async Task A_link_that_breaks_after_another_took_the_order_keeps_the_job()
    {
        await using var h = await UpdatesHost.StartAsync();
        await h.RefreshAsync();
        var links = h.Services.GetRequiredService<AgentLinks>();
        await using var system = await FakeAgent.ConnectAsync(links, h.MemberHost, OldInstall.MemberId, "host", "0.7.1", takesUpdates: true);
        await using var session = await FakeAgent.ConnectAsync(links, h.MemberHost, OldInstall.MemberId, "desktop", "0.7.1", breaks: true);
        var started = await h.StartUpdateAsync(Member, $"agent:{h.MemberHost:D}");
        Assert.Equal(HttpStatusCode.OK, started.Status);
        Assert.Equal(["host"], (await h.Data.ScalarAsync<string[]>("select roles from update_jobs where id = $1", CancellationToken.None, started.Body.GetProperty("jobId").GetGuid()))!);
    }

    [Fact]
    public async Task An_order_the_docker_app_did_not_answer_in_time_keeps_a_job_that_ends_lost()
    {
        await using var h = await UpdatesHost.StartAsync();
        h.Install("todo", "1.0.0");
        await h.RefreshAsync();
        h.Docker.OnInstall = () => throw new TaskCanceledException("timed out");
        var started = await h.StartUpdateAsync(Owner, "app:todo");
        Assert.Equal(HttpStatusCode.OK, started.Status);
        var job = started.Body.GetProperty("jobId").GetString()!;
        Assert.Equal("running", (await h.StartUpdateAsync(Owner, "app:todo")).Code);          // the reinstall may be running: no second order
        h.Clock.Advance(UpdateWorker.MaybeWait + TimeSpan.FromSeconds(1));
        Assert.Equal(1, await h.Worker.FollowAsync(CancellationToken.None));
        var end = (await h.JobAsync(Owner, job)).Body;
        Assert.Equal(("failed", "lost"), (end.GetProperty("outcome").GetString(), end.GetProperty("code").GetString()));
    }

    [Fact]
    public async Task A_connection_that_breaks_after_the_order_keeps_the_job_and_the_docker_app_settles_it()
    {
        await using var h = await UpdatesHost.StartAsync();
        h.Install("todo", "1.0.0");
        await h.RefreshAsync();
        h.Docker.OnInstall = () => throw new HttpRequestException(HttpRequestError.ResponseEnded, "the connection broke");
        var started = await h.StartUpdateAsync(Owner, "app:todo");
        Assert.Equal(HttpStatusCode.OK, started.Status);
        var job = started.Body.GetProperty("jobId").GetString()!;
        h.Clock.Advance(UpdateWorker.UnsentWait + TimeSpan.FromSeconds(1));
        h.Docker.Reachable = false;
        Assert.Equal(0, await h.Worker.FollowAsync(CancellationToken.None));          // cannot be asked: the job stays
        h.Docker.Reachable = true;
        h.Install("todo", "1.3.1");
        h.Clock.Advance(UpdateWorker.AskEvery);
        Assert.Equal(1, await h.Worker.FollowAsync(CancellationToken.None));
        var end = (await h.JobAsync(Owner, job)).Body;
        Assert.Equal(("done", "ok"), (end.GetProperty("outcome").GetString(), end.GetProperty("code").GetString()));
    }

    [Fact]
    public async Task A_waiting_version_is_not_announced_again_after_a_month()
    {
        await using var h = await UpdatesHost.StartAsync();
        await h.RefreshAsync();
        await h.Worker.NoticesAsync(CancellationToken.None);
        await h.Data.ExecAsync("update update_announced set announced = announced - interval '40 days'", CancellationToken.None);
        await h.Data.ExecAsync("insert into update_announced (item_id, version, announced) values ('app:gone', '1.0.0', now() - interval '40 days')", CancellationToken.None);
        await h.RefreshAsync();
        await h.Worker.NoticesAsync(CancellationToken.None);
        Assert.Equal(1, await h.CountNoticesAsync(OldInstall.MemberId, "update.available"));
        Assert.Equal(0L, await h.Data.ScalarAsync<long>("select count(*) from update_announced where item_id = 'app:gone'", CancellationToken.None));
    }

    [Fact]
    public async Task A_list_that_cannot_be_made_does_not_stop_the_jobs_and_a_long_label_is_cut()
    {
        await using var h = await UpdatesHost.StartAsync();
        h.Docker.Catalog[0] = ("todo", new string('x', 500), "1.3.1", false, "home", 0, null);
        h.Install("todo", "1.0.0");
        await h.RefreshAsync();
        Assert.Equal(200, await h.Data.ScalarAsync<int>("select char_length(name) from update_items where id = 'app:todo'", CancellationToken.None));
        var job = (await h.StartUpdateAsync(Owner, "app:todo")).Body.GetProperty("jobId").GetString()!;
        h.Docker.Jobs.Values.Single(j => j.Replace).Outcome = "ok";
        await h.Data.ExecAsync("create function broken() returns trigger language plpgsql as 'begin raise exception ''on purpose''; end'", CancellationToken.None);
        await h.Data.ExecAsync("create trigger broken before insert on update_items for each row execute function broken()", CancellationToken.None);
        await Assert.ThrowsAnyAsync<Exception>(() => h.RefreshAsync());          // the list cannot be written
        await h.Worker.RoundAsync(CancellationToken.None);
        Assert.Equal("done", (await h.JobAsync(Owner, job)).Body.GetProperty("outcome").GetString());
        Assert.Equal(1, await h.CountNoticesAsync(OldInstall.OwnerId, "update.done"));
    }

    [Theory]
    [InlineData("{\"id\":\"\\ud800\"}")]
    [InlineData("{\"id\":\"a\\u0000b\"}")]
    [InlineData("{\"id\":\"xxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxxx\"}")]
    public async Task A_start_with_an_id_that_is_no_id_is_a_bad_request(string body)
    {
        await using var h = await UpdatesHost.StartAsync();
        var no = await h.SendAsync(HttpMethod.Post, UpdatePaths.Start, h.Key, Owner, body);
        Assert.Equal((HttpStatusCode.BadRequest, "bad_request"), (no.Status, no.Code));
    }

    [Fact]
    public async Task The_texts_of_the_notices_stand_in_both_languages_with_the_same_keys()
    {
        var root = Path.GetFullPath(Path.Combine(AppContext.BaseDirectory, "../../../../../src/JulOS/Texts"));
        string[] keys = [.. new[] { "available", "done", "put_back" }.SelectMany(k => new[] { $"notice.update.{k}.title", $"notice.update.{k}.body" }), "connect.scope.updates", "link.scope.updates"];
        foreach (var file in new[] { "de.txt", "en.txt" })
        {
            var lines = await File.ReadAllLinesAsync(Path.Combine(root, file));
            foreach (var key in keys) Assert.Contains(lines, l => l.StartsWith(key + " = ", StringComparison.Ordinal));
        }
        await Task.CompletedTask;
    }
}
