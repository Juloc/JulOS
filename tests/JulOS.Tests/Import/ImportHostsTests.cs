using Base.Data;
using Microsoft.AspNetCore.TestHost;
using JulOS.Hosts;
using JulOS.Import;
using JulOS.Tests.Hosts;
using JulOS.Tests.Hub;
using Target = JulOS.Tests.Import.ImportAccountsTests.Target;

namespace JulOS.Tests.Import;

/// <summary>Step 6a: the machines on the import. The hosts and agents of the people who are carried come with their ids and the HASH of each token as it was, so an agent that is installed connects to the new JulOS unchanged; connections and host logins stay in the backup.</summary>
public class ImportHostsTests
{
    [Fact]
    public async Task The_hosts_and_agents_are_carried_with_their_token_hashes_and_what_is_left_out_is_counted()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        await old.AddHostsAsync();
        await using var target = await Target.CreateAsync();
        var dir = ImportAccountsTests.Scratch();
        try
        {
            var report = await target.Importer().RunAsync(old.Connection, ImportAccountsTests.KeyFile(dir));
            Assert.All(report.Counts, c => Assert.True(c.Matches, c.Table));
            Assert.Contains(new ImportCount("hosts", 4, 3, 1), report.Counts);               // the leftover's machine goes with the person
            Assert.Contains(new ImportCount("agents", 3, 2, 1), report.Counts);

            Assert.Equal(3, await target.CountAsync("hosts"));
            Assert.Equal(2, await target.CountAsync("agents"));
            Assert.Equal(OldInstall.OldTokenHash(OldInstall.OwnerAgentToken), await target.Data.ScalarAsync<string>("select token_hash from agents where host_id = $1", CancellationToken.None, OldInstall.OwnerHostId));
            Assert.Equal(OldInstall.OldTokenHash(OldInstall.MemberAgentToken), await target.Data.ScalarAsync<string>("select token_hash from agents where host_id = $1", CancellationToken.None, OldInstall.MemberHostId));
            Assert.Equal(AgentCredentials.HashToken(OldInstall.OwnerAgentToken), OldInstall.OldTokenHash(OldInstall.OwnerAgentToken));          // the old and the new hash are the same function
            Assert.Equal(OldInstall.OwnerId, await target.Data.ScalarAsync<Guid>("select user_id from hosts where id = $1", CancellationToken.None, OldInstall.OwnerHostId));
            Assert.Equal("Test Desktop", await target.Data.ScalarAsync<string>("select name from hosts where id = $1", CancellationToken.None, OldInstall.OwnerHostId));
            Assert.Equal("test-desktop", await target.Data.ScalarAsync<string>("select hostname from hosts where id = $1", CancellationToken.None, OldInstall.OwnerHostId));          // what the agent said fills the host
            Assert.Null(await target.Data.ScalarAsync<string>("select hostname from hosts where id = $1", CancellationToken.None, OldInstall.BareHostId));
            Assert.True(await target.Data.ScalarAsync<bool>("select auto_update from agents where host_id = $1", CancellationToken.None, OldInstall.OwnerHostId));
            Assert.Equal("updates", await target.Data.ScalarAsync<string>("select control from agents where host_id = $1", CancellationToken.None, OldInstall.OwnerHostId));
            Assert.Equal("linux-host", await target.Data.ScalarAsync<string>("select platform from agents where host_id = $1", CancellationToken.None, OldInstall.MemberHostId));
            Assert.Equal("desktop", await target.Data.ScalarAsync<string>("select role from agents where host_id = $1", CancellationToken.None, OldInstall.OwnerHostId));          // the platform is no "-host" one: the same rule as migration 011
            Assert.Equal("host", await target.Data.ScalarAsync<string>("select role from agents where host_id = $1", CancellationToken.None, OldInstall.MemberHostId));
            Assert.Equal(2, await target.Data.ScalarAsync<long>("select count(*) from agents where legacy", CancellationToken.None));          // an agent of the old JulOS is a legacy single agent
            Assert.Equal(0, await target.CountAsync("agent_codes"));                          // ten minutes: not carried
            Assert.Equal(0, await target.Data.ScalarAsync<long>("select count(*) from hosts where id = $1", CancellationToken.None, OldInstall.PendingHostId));

            Assert.Contains(report.Notes, n => n.Contains("2 agent(s) carried"));
            Assert.Contains(report.Notes, n => n.Contains("1 open enrolment code"));
            Assert.Contains(report.Notes, n => n.Contains("2 saved connection(s)") && n.Contains("vault"));
            Assert.DoesNotContain(report.Notes, n => n.Contains(OldInstall.OwnerAgentToken) || n.Contains(OldInstall.OldTokenHash(OldInstall.OwnerAgentToken)));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_failure_after_the_machines_leaves_nothing_and_a_copy_from_before_the_hosts_imports_as_before()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        await old.AddHostsAsync();
        await using var target = await Target.CreateAsync();
        var dir = ImportAccountsTests.Scratch();
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => target.Importer(step => { if (step == "hosts") throw new InvalidOperationException("forced"); }).RunAsync(old.Connection, ImportAccountsTests.KeyFile(dir)));
            Assert.Equal(0, await target.CountAsync("hosts"));
            Assert.Equal(0, await target.CountAsync("users"));
        }
        finally { Directory.Delete(dir, true); }

        // a copy without the tables of the machines: nothing to carry, no line in the report
        await using var plain = await OldInstall.CreateAsync(AppKit.Database());
        await plain.DropHostsAsync();
        await using var second = await Target.CreateAsync();
        var dir2 = ImportAccountsTests.Scratch();
        try
        {
            var report = await second.Importer().RunAsync(plain.Connection, ImportAccountsTests.KeyFile(dir2));
            Assert.DoesNotContain(report.Counts, c => c.Table is "hosts" or "agents");
            Assert.Equal(0, await second.CountAsync("hosts"));
        }
        finally { Directory.Delete(dir2, true); }
    }

    [Fact]
    public void The_plan_refuses_a_name_the_new_table_would_refuse_and_more_than_twenty_machines_of_one_person()
    {
        var person = Guid.NewGuid();
        var box = new Base.Accounts.SecretBox(Convert.ToBase64String(new byte[32]));
        OldAccounts Old(OldHosts hosts) => new([new OldPerson(person, "test-one", "hash", "JBSWY3DPEHPK3PXP", true, 0, DateTimeOffset.UnixEpoch, Guid.NewGuid())], [], [], [], null, OldIssuer.Empty, null, hosts);
        var tooLong = new OldHosts([new OldHost(Guid.NewGuid(), person, new string('x', 61), DateTimeOffset.UnixEpoch)], [], 0, 0);
        Assert.Contains("name the new JulOS does not accept", Assert.Throws<ImportException>(() => AccountPlanner.Make(Old(tooLong), box, box)).Message);
        var many = new OldHosts([.. Enumerable.Range(0, 21).Select(i => new OldHost(Guid.NewGuid(), person, "Machine " + i, DateTimeOffset.UnixEpoch))], [], 0, 0);
        Assert.Contains("allows 20", Assert.Throws<ImportException>(() => AccountPlanner.Make(Old(many), box, box)).Message);
        var ok = new OldHosts([new OldHost(Guid.NewGuid(), person, "Machine", DateTimeOffset.UnixEpoch)], [], 3, 0);
        Assert.Equal(3, AccountPlanner.Make(Old(ok), box, box).Hosts!.OpenCodes);
    }

    [Fact]
    public async Task An_agent_that_was_installed_with_the_old_JulOS_connects_to_the_new_one_with_the_same_token_and_a_removed_one_does_not()
    {
        await using var host = await IssuerHost.StartAsync(hosts: true);
        var kit = host.Kit;
        await using var wire = new Wire(kit);

        using var owner = await wire.ConnectAsync(OldInstall.OwnerAgentToken);
        Assert.Equal("welcome", await HostsHost.HelloAsync(owner, "0.7.1"));
        using var member = await wire.ConnectAsync(OldInstall.MemberAgentToken);
        Assert.Equal("welcome", await HostsHost.HelloAsync(member, "0.5.0", "linux-host", ["host", "sysinfo"]));
        await Assert.ThrowsAnyAsync<Exception>(() => wire.ConnectAsync(OldInstall.PendingAgentToken));          // the leftover's agent was not carried

        // the owner's page shows it online (the member's agent is not on the owner's list)
        var token = await host.SessionOfAsync(OldInstall.OwnerId);
        Assert.Contains("Online", await wire.PageAsync("/hosts", token));
        Assert.DoesNotContain("Test Server", await wire.PageAsync("/hosts", token));
    }

    /// <summary>The link and a page as an agent and a person do it against the imported host.</summary>
    private sealed class Wire(AppKit kit) : IAsyncDisposable
    {
        public async Task<System.Net.WebSockets.WebSocket> ConnectAsync(string token)
        {
            var client = kit.App.GetTestServer().CreateWebSocketClient();
            client.ConfigureRequest = r => r.Headers["Authorization"] = "Bearer " + token;
            return await client.ConnectAsync(new Uri("ws://localhost" + HostPaths.Link), CancellationToken.None);
        }

        public async Task<string> PageAsync(string path, string session)
        {
            using var request = new HttpRequestMessage(HttpMethod.Get, path);
            request.Headers.Add("Cookie", Base.Service.Cookies.SessionName(new Base.Service.AppId(JulOSHost.AppIdValue), https: false) + "=" + session);
            request.Headers.Add("Accept-Language", "en");
            using var response = await kit.Client.SendAsync(request);
            return await response.Content.ReadAsStringAsync();
        }

        public ValueTask DisposeAsync() => ValueTask.CompletedTask;
    }
}
