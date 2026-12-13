using Base.Data;
using System.Net;
using Npgsql;
using JulOS.Hosts;

namespace JulOS.Tests.Hosts;

/// <summary>Two agents per machine (decision 93): which role gets a request, the fallback for an old single agent, a code that is made for one role, and the migration of the agents that exist already.</summary>
public class AgentRoleTests
{
    private sealed record Link(string Role, string[] Caps, bool Legacy = false);

    private static Link? Pick(string path, Link? host, Link? desktop, params string[] enrolled) => AgentRoute.Pick(path, host, desktop, enrolled, l => l.Caps, l => l.Legacy);

    private static readonly Link Service = new("host", ["host", "sysinfo", "updates"]), Session = new("desktop", ["desktop"]), OldBoth = new("desktop", ["desktop", "host", "sysinfo"], Legacy: true);

    [Theory]
    [InlineData("/v1/host/sysinfo", "host")]
    [InlineData("/v1/host/files/list", "host")]
    [InlineData("/v1/host/updates/install?x=1", "host")]
    [InlineData("/v1/windows", "desktop")]
    [InlineData("/v1/apps/launch", "desktop")]
    [InlineData("/v1/clipboard?a=/v1/host/sysinfo", "desktop")]
    [InlineData("/v1/hostile", "desktop")]
    [InlineData("/v1/host", "desktop")]
    [InlineData("/v1/mode", "desktop")]
    public void A_path_under_v1_host_goes_to_the_host_role_and_every_other_path_to_the_desktop_role(string path, string role)
    {
        Assert.Equal(role, AgentRoute.RoleFor(path));
        Assert.Same(role == "host" ? Service : Session, Pick(path, Service, Session, "host", "desktop"));
    }

    [Fact]
    public void Without_an_agent_of_the_wanted_role_a_legacy_agent_that_holds_the_needed_word_is_asked_in_its_place()
    {
        Assert.Same(OldBoth, Pick("/v1/host/sysinfo", null, OldBoth, "desktop"));                  // a legacy single agent (enrolled before the roles) answers both
        var oldInHostSlot = OldBoth with { Role = "host" };
        Assert.Same(oldInHostSlot, Pick("/v1/windows", oldInHostSlot, null, "host"));
        Assert.Null(Pick("/v1/host/sysinfo", null, OldBoth with { Caps = ["desktop"] }, "desktop"));          // the word is missing
        Assert.Null(Pick("/v1/windows", null, null));
        // the wanted role wins over a legacy agent in the other place
        Assert.Same(Service, Pick("/v1/host/sysinfo", Service, OldBoth, "host", "desktop"));
    }

    [Fact]
    public void A_legacy_agent_is_not_asked_in_the_place_of_a_role_that_is_enrolled_even_while_that_agent_is_offline()
    {
        Assert.Null(Pick("/v1/host/sysinfo", null, OldBoth, "desktop", "host"));                  // the system service has its row, it is only not connected now
        Assert.Null(Pick("/v1/windows", OldBoth with { Role = "host" }, null, "host", "desktop"));
    }

    [Fact]
    public void An_agent_that_is_not_legacy_never_gets_the_request_of_the_other_role_whatever_words_it_says()
    {
        Assert.Null(Pick("/v1/host/sysinfo", null, Session));                                                           // a desktop role agent alone
        var claims = new Link("desktop", ["host"]);                                                                    // a desktop token that says only "host" in its hello, the host service offline
        Assert.Null(Pick("/v1/host/sysinfo", null, claims, "desktop"));
        Assert.Null(Pick("/v1/host/files/write", null, Session with { Caps = ["desktop", "host", "sysinfo"] }, "desktop"));
        Assert.Same(Service, Pick("/v1/host/files/write", Service, Session with { Caps = ["desktop", "host"] }, "host", "desktop"));
        Assert.Null(Pick("/v1/windows", Service, null, "host"));                                                       // and the service is never asked for a window
    }

    [Fact]
    public void A_machine_with_two_agents_is_one_agent_for_lists_and_apps_with_the_words_of_both_and_the_state_of_either()
    {
        var at = DateTimeOffset.Parse("2026-12-11T10:00:00Z");
        var service = new AgentView(false, "0.14.0", "linux-host", "host", ["host", "sysinfo"], ["updates"], at, false, false, true, "host");
        var session = new AgentView(true, "0.14.0", "linux-x11", "desktop", ["desktop"], [], at.AddMinutes(5), false, false, true, "desktop");
        var merged = HostViews.Merge([service, session]);
        Assert.Equal("host", merged.Role);                                           // the values are those of the agent that answers host requests
        Assert.Equal("0.14.0", merged.Version);
        Assert.True(merged.Online);                                                  // the session is on
        Assert.Equal("desktop", merged.Kind);
        Assert.Equal(["desktop", "host", "sysinfo"], merged.Caps);
        Assert.Equal(at.AddMinutes(5), merged.LastSeen);
        Assert.Equal(["updates"], merged.Allow);                                     // the words belong to the service
        Assert.Same(service, HostViews.Merge([service]));                            // one agent stays as it is
    }

    [Fact]
    public async Task Enrolling_one_role_keeps_the_token_of_the_other_role_and_replaces_only_the_token_of_the_same_role()
    {
        await using var h = await HostsHost.StartAsync();
        var host = await h.AddHostAsync(h.Alice.Id, "Test Desktop");
        var forHost = (await h.EnrolAsync(await h.AddCodeAsync(h.Alice.Id, host, "host"))).Body;
        await h.AddAgentAsync(h.Alice.Id, host, "0.13.0", "linux-x11", "desktop", legacy: true);          // an older single agent is there: enrolling replaces it and the new one is not legacy
        var forDesktop = (await h.EnrolAsync(await h.AddCodeAsync(h.Alice.Id, host, "desktop"))).Body;
        Assert.Equal("host", forHost.GetProperty("role").GetString());
        Assert.Equal("desktop", forDesktop.GetProperty("role").GetString());
        var hostToken = forHost.GetProperty("token").GetString()!;
        var desktopToken = forDesktop.GetProperty("token").GetString()!;
        async Task<string?> RoleOf(string token) => await h.Kit.Data.ScalarAsync<string>("select role from agents where token_hash = $1", CancellationToken.None, AgentCredentials.HashToken(token));
        Assert.Equal(2, await h.Kit.Data.ScalarAsync<long>("select count(*) from agents where host_id = $1", CancellationToken.None, host));
        Assert.Equal("host", await RoleOf(hostToken));
        Assert.Equal("desktop", await RoleOf(desktopToken));

        Assert.False(await h.Kit.Data.ScalarAsync<bool>("select legacy from agents where host_id = $1 and role = 'desktop'", CancellationToken.None, host));          // a new enrolment is never legacy
        // the desktop is enrolled again: its old token dies, the token of the host role stays
        var again = (await h.EnrolAsync(await h.AddCodeAsync(h.Alice.Id, host, "desktop"))).Body.GetProperty("token").GetString()!;
        Assert.Equal(2, await h.Kit.Data.ScalarAsync<long>("select count(*) from agents where host_id = $1", CancellationToken.None, host));
        Assert.Null(await RoleOf(desktopToken));
        Assert.Equal("desktop", await RoleOf(again));
        Assert.Equal("host", await RoleOf(hostToken));
    }

    [Fact]
    public async Task The_page_makes_one_code_per_role_and_a_role_that_is_none_cannot_be_stored()
    {
        await using var h = await HostsHost.StartAsync();
        var host = await h.AddHostAsync(h.Alice.Id, "Test Desktop");
        await h.PostAsync($"/hosts/{host}/pair", h.Alice);
        Assert.Equal(new[] { "desktop", "host" }, await h.Kit.Data.QueryAsync("select role from agent_codes where host_id = $1 order by role", r => r.GetString(0), CancellationToken.None, host));
        // a role that is none cannot be stored
        await Assert.ThrowsAsync<PostgresException>(async () => await h.AddCodeAsync(h.Alice.Id, host, "root"));
    }

    [Fact]
    public async Task The_migration_makes_an_agent_with_the_word_desktop_or_a_platform_that_is_no_host_one_a_desktop_role_agent_and_every_other_one_a_host_role_agent()
    {
        var admin = AppKit.Database();
        var schema = "t_mig_" + Guid.NewGuid().ToString("N");
        await using var root = NpgsqlDataSource.Create(admin);
        await using (var create = root.CreateCommand($"create schema {schema}")) await create.ExecuteNonQueryAsync();
        try
        {
            await using var source = NpgsqlDataSource.Create(new NpgsqlConnectionStringBuilder(admin) { SearchPath = schema }.ConnectionString);
            async Task Run(string sql) { await using var cmd = source.CreateCommand(sql); await cmd.ExecuteNonQueryAsync(); }
            async Task<string> One(string sql) { await using var cmd = source.CreateCommand(sql); return (string)(await cmd.ExecuteScalarAsync())!; }
            string Script(string name)
            {
                using var stream = typeof(JulOSHost).Assembly.GetManifestResourceStream("migrations/julos/" + name)!;
                return new StreamReader(stream).ReadToEnd();
            }
            await Run("create table users (id uuid primary key)");
            await Run(Script("009_hosts.sql"));
            await Run("insert into users (id) values ('00000000-0000-7000-8000-0000000000a1')");
            foreach (var (n, caps, platform) in new[] { (1, "{desktop,host,sysinfo}", "linux-x11"), (2, "{host,sysinfo}", "linux-host"), (3, "{}", "linux-host"), (4, "{desktop}", "linux-host"), (5, "{}", "windows"), (6, "{host}", null) })
            {
                await Run($"insert into hosts (id, user_id, name) values ('00000000-0000-7000-8000-00000000010{n}', '00000000-0000-7000-8000-0000000000a1', 'test-{n}')");
                await Run($"insert into agents (host_id, user_id, token_hash, caps, platform) values ('00000000-0000-7000-8000-00000000010{n}', '00000000-0000-7000-8000-0000000000a1', 'made-up-hash-{n}', '{caps}', {(platform is null ? "null" : $"'{platform}'")})");
            }
            await Run("insert into agent_codes (code_hash, host_id, user_id, expires_at) values ('made-up-code', '00000000-0000-7000-8000-000000000101', '00000000-0000-7000-8000-0000000000a1', now() + interval '5 minutes')");

            await Run(Script("011_agent_roles.sql"));

            Assert.Equal("desktop,host,host,desktop,desktop,desktop", await One("select string_agg(role, ',' order by token_hash) from agents"));
            Assert.Equal("host", await One("select role from agent_codes"));
            Assert.Equal("true,true,true,true,true,true", await One("select string_agg(legacy::text, ',') from agents"));          // every agent that exists now is legacy: the server decides the fallback, no hello does
            // a machine may now have one agent of each role, and not two of one
            await Run("insert into agents (host_id, user_id, token_hash, caps, role) values ('00000000-0000-7000-8000-000000000101', '00000000-0000-7000-8000-0000000000a1', 'made-up-hash-7', '{host}', 'host')");
            Assert.Equal("false", await One("select legacy::text from agents where token_hash = 'made-up-hash-7'"));          // a new one is not
            await Assert.ThrowsAsync<PostgresException>(() => Run("insert into agents (host_id, user_id, token_hash, role) values ('00000000-0000-7000-8000-000000000101', '00000000-0000-7000-8000-0000000000a1', 'made-up-hash-8', 'host')"));
        }
        finally { await using var drop = root.CreateCommand($"drop schema {schema} cascade"); await drop.ExecuteNonQueryAsync(); }
    }
}
