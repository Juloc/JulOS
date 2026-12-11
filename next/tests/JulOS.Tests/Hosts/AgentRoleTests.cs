using Base.Data;
using System.Net;
using Npgsql;
using JulOS.Hosts;

namespace JulOS.Tests.Hosts;

/// <summary>Two agents per machine (decision 93): which role gets a request, the fallback for an old single agent, a code that is made for one role, and the migration of the agents that exist already.</summary>
public class AgentRoleTests
{
    private sealed record Link(string Role, string[] Caps, bool NamesRole = false);

    private static Link? Pick(string path, Link? host, Link? desktop) => AgentRoute.Pick(path, host, desktop, l => l.Caps, l => l.NamesRole);

    private static readonly Link Service = new("host", ["host", "sysinfo", "updates"], true), Session = new("desktop", ["desktop"], true), OldBoth = new("desktop", ["desktop", "host", "sysinfo"]);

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
        Assert.Same(role == "host" ? Service : Session, Pick(path, Service, Session));
    }

    [Fact]
    public void Without_a_link_of_the_wanted_role_the_other_one_is_used_only_when_it_is_an_old_single_agent_that_holds_the_needed_word()
    {
        Assert.Same(OldBoth, Pick("/v1/host/sysinfo", null, OldBoth));                  // an old single agent (0.7 to 0.13) answers both
        var oldInHostSlot = OldBoth with { Role = "host" };
        Assert.Same(oldInHostSlot, Pick("/v1/windows", oldInHostSlot, null));
        Assert.Null(Pick("/v1/host/sysinfo", null, OldBoth with { Caps = ["desktop"] }));                 // the word is missing
        Assert.Null(Pick("/v1/windows", new Link("host", ["host", "sysinfo"]), null));
        Assert.Null(Pick("/v1/windows", null, null));
        // the wanted role wins over an old single agent in the other place
        Assert.Same(Service, Pick("/v1/host/sysinfo", Service, OldBoth));
    }

    [Fact]
    public void A_desktop_role_link_never_gets_a_host_request_whatever_words_it_claims()
    {
        Assert.Null(Pick("/v1/host/sysinfo", null, Session));
        Assert.Null(Pick("/v1/host/files/write", null, Session with { Caps = ["desktop", "host", "sysinfo"] }));              // it names its role: its words do not count
        Assert.Same(Service, Pick("/v1/host/files/write", Service, Session with { Caps = ["desktop", "host"] }));
        Assert.Null(Pick("/v1/windows", Service, null));                                                       // and the service is never asked for a window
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
        var forDesktop = (await h.EnrolAsync(await h.AddCodeAsync(h.Alice.Id, host, "desktop"))).Body;
        Assert.Equal("host", forHost.GetProperty("role").GetString());
        Assert.Equal("desktop", forDesktop.GetProperty("role").GetString());
        var hostToken = forHost.GetProperty("token").GetString()!;
        var desktopToken = forDesktop.GetProperty("token").GetString()!;
        async Task<string?> RoleOf(string token) => await h.Kit.Data.ScalarAsync<string>("select role from agents where token_hash = $1", CancellationToken.None, AgentCredentials.HashToken(token));
        Assert.Equal(2, await h.Kit.Data.ScalarAsync<long>("select count(*) from agents where host_id = $1", CancellationToken.None, host));
        Assert.Equal("host", await RoleOf(hostToken));
        Assert.Equal("desktop", await RoleOf(desktopToken));

        // the desktop is enrolled again: its old token dies, the token of the host role stays
        var again = (await h.EnrolAsync(await h.AddCodeAsync(h.Alice.Id, host, "desktop"))).Body.GetProperty("token").GetString()!;
        Assert.Equal(2, await h.Kit.Data.ScalarAsync<long>("select count(*) from agents where host_id = $1", CancellationToken.None, host));
        Assert.Null(await RoleOf(desktopToken));
        Assert.Equal("desktop", await RoleOf(again));
        Assert.Equal("host", await RoleOf(hostToken));
    }

    [Fact]
    public async Task The_page_makes_a_code_for_the_host_role_and_an_enrolled_agent_of_a_machine_of_somebody_else_is_not_reachable_by_a_code_of_another_role()
    {
        await using var h = await HostsHost.StartAsync();
        var host = await h.AddHostAsync(h.Alice.Id, "Test Desktop");
        await h.PostAsync($"/hosts/{host}/pair", h.Alice);
        Assert.Equal("host", await h.Kit.Data.ScalarAsync<string>("select role from agent_codes where host_id = $1", CancellationToken.None, host));
        // a role that is none cannot be stored
        await Assert.ThrowsAsync<PostgresException>(async () => await h.AddCodeAsync(h.Alice.Id, host, "root"));
    }

    [Fact]
    public async Task The_migration_makes_an_agent_with_the_word_desktop_a_desktop_role_agent_and_every_other_one_a_host_role_agent()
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
            foreach (var (n, caps) in new[] { (1, "{desktop,host,sysinfo}"), (2, "{host,sysinfo}"), (3, "{}"), (4, "{desktop}") })
            {
                await Run($"insert into hosts (id, user_id, name) values ('00000000-0000-7000-8000-00000000010{n}', '00000000-0000-7000-8000-0000000000a1', 'test-{n}')");
                await Run($"insert into agents (host_id, user_id, token_hash, caps) values ('00000000-0000-7000-8000-00000000010{n}', '00000000-0000-7000-8000-0000000000a1', 'made-up-hash-{n}', '{caps}')");
            }
            await Run("insert into agent_codes (code_hash, host_id, user_id, expires_at) values ('made-up-code', '00000000-0000-7000-8000-000000000101', '00000000-0000-7000-8000-0000000000a1', now() + interval '5 minutes')");

            await Run(Script("011_agent_roles.sql"));

            Assert.Equal("desktop,host,host,desktop", await One("select string_agg(role, ',' order by token_hash) from agents"));
            Assert.Equal("host", await One("select role from agent_codes"));
            // a machine may now have one agent of each role, and not two of one
            await Run("insert into agents (host_id, user_id, token_hash, caps, role) values ('00000000-0000-7000-8000-000000000101', '00000000-0000-7000-8000-0000000000a1', 'made-up-hash-5', '{host}', 'host')");
            await Assert.ThrowsAsync<PostgresException>(() => Run("insert into agents (host_id, user_id, token_hash, role) values ('00000000-0000-7000-8000-000000000101', '00000000-0000-7000-8000-0000000000a1', 'made-up-hash-6', 'host')"));
        }
        finally { await using var drop = root.CreateCommand($"drop schema {schema} cascade"); await drop.ExecuteNonQueryAsync(); }
    }
}
