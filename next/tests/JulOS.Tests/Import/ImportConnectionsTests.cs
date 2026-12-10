using System.Text.Json;
using Base.Data;
using JulOS.Import;
using JulOS.Vault;
using Target = JulOS.Tests.Import.ImportAccountsTests.Target;

namespace JulOS.Tests.Import;

/// <summary>The saved connections of the old JulOS go into the vault of the Remote app (keys <c>conn.&lt;id&gt;</c>), with the login the old JulOS used; an entry that is there is never overwritten.</summary>
public class ImportConnectionsTests
{
    private static readonly Guid AppId = Guid.Parse("cccccccc-0000-4000-8000-000000000001");

    private static async Task<(Target Target, OldInstall Old)> SetUpAsync()
    {
        var old = await OldInstall.CreateAsync(AppKit.Database());
        await old.AddConnectionsAsync();
        var target = await Target.CreateAsync();
        var dir = ImportAccountsTests.Scratch();
        try { await target.Importer().RunAsync(old.Connection, ImportAccountsTests.KeyFile(dir)); }
        finally { Directory.Delete(dir, true); }
        await target.Data.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, client_id, base_url) values ($1, 'https://remote.example.com', 'Remote', 'https://remote.example.com/back', $2, 'x', now(), 'app', $3)",
            CancellationToken.None, AppId, new[] { "vault" }, OldInstall.IssuerAddress);
        await target.Data.ExecAsync("delete from hosts where id = $1", CancellationToken.None, OldInstall.BareHostId);          // a machine the new JulOS does not have
        return (target, old);
    }

    private static async Task<JsonElement?> ReadAsync(Target target, Guid person, Guid connection)
    {
        await using var sql = new SqlScope(target.Data);
        var (entry, broken) = await VaultStore.ReadAsync(sql, target.Box, AppId, person, ConnectionPlanner.KeyOf(connection), CancellationToken.None);
        Assert.False(broken);
        return entry is null ? null : JsonDocument.Parse(entry.Value).RootElement.Clone();
    }

    [Fact]
    public async Task Connections_come_into_the_vault_with_the_resolved_login_and_every_count_is_told()
    {
        var (target, old) = await SetUpAsync();
        await using var _ = target; await using var __ = old;
        var dir = ImportAccountsTests.Scratch();
        try
        {
            var report = await new ImportConnections(target.Data, target.Connection, target.Box).RunAsync(old.Connection, ImportAccountsTests.KeyFile(dir), AppId);
            Assert.Equal(new ConnectionsReport(4, 0, 1, 1, 0), report);          // rdp, ssh, screen, lost host; the leftover has no person; one password of another key

            // the host login holds for the address it was set for: its user and its password, the machine is carried
            var rdp = (await ReadAsync(target, OldInstall.MemberId, OldInstall.RdpId))!.Value;
            Assert.Equal(1, rdp.GetProperty("v").GetInt32());
            Assert.Equal("rdp", rdp.GetProperty("kind").GetString());
            Assert.Equal(OldInstall.HostLoginUser, rdp.GetProperty("user").GetString());
            Assert.Equal(OldInstall.HostLoginPassword, rdp.GetProperty("secret").GetProperty("password").GetString());
            Assert.Equal("", rdp.GetProperty("secret").GetProperty("privateKey").GetString());
            Assert.Equal(OldInstall.MemberHostId.ToString("D"), rdp.GetProperty("hostId").GetString());
            Assert.Equal("192.0.2.10", rdp.GetProperty("address").GetString());
            Assert.Equal(3389, rdp.GetProperty("port").GetInt32());
            Assert.Equal("EXAMPLE", rdp.GetProperty("domain").GetString());
            Assert.Equal("en", rdp.GetProperty("layout").GetString());
            Assert.Equal("1280x720", rdp.GetProperty("resolution").GetString());
            Assert.True(rdp.GetProperty("driveShare").GetBoolean() && rdp.GetProperty("driveWrite").GetBoolean() && rdp.GetProperty("performance").GetBoolean() && rdp.GetProperty("sound").GetBoolean());
            Assert.False(rdp.GetProperty("askEachTime").GetBoolean());
            Assert.Equal("AA:BB", rdp.GetProperty("trust").GetProperty("cert").GetString());

            // another address: the connection's own login and password, the terminal's program fields
            var ssh = (await ReadAsync(target, OldInstall.MemberId, OldInstall.SshId))!.Value;
            Assert.Equal("ssh", ssh.GetProperty("kind").GetString());
            Assert.Equal("sshuser", ssh.GetProperty("user").GetString());
            Assert.Equal(OldInstall.OwnConnectionPassword, ssh.GetProperty("secret").GetProperty("password").GetString());
            Assert.Equal("custom", ssh.GetProperty("ssh").GetProperty("program").GetString());
            Assert.Equal("/tmp", ssh.GetProperty("ssh").GetProperty("workDir").GetString());
            Assert.True(ssh.GetProperty("ssh").GetProperty("keepAlive").GetBoolean());
            Assert.Equal("echo hi", ssh.GetProperty("ssh").GetProperty("command").GetString());
            Assert.Equal("SHA256:xyz", ssh.GetProperty("trust").GetProperty("hostKey").GetString());

            // "own login" wins over the host login even for its address
            var screen = (await ReadAsync(target, OldInstall.MemberId, OldInstall.ScreenId))!.Value;
            Assert.Equal("vnc", screen.GetProperty("kind").GetString());
            Assert.Equal("vncuser", screen.GetProperty("user").GetString());
            Assert.Equal(OldInstall.OwnConnectionPassword, screen.GetProperty("secret").GetProperty("password").GetString());

            // a machine the new JulOS does not have: no hostId, the connection still comes
            Assert.Equal(JsonValueKind.Null, (await ReadAsync(target, OldInstall.MemberId, OldInstall.LostHostId))!.Value.GetProperty("hostId").ValueKind);
            Assert.Null(await ReadAsync(target, OldInstall.MemberId, OldInstall.BrokenId));
            Assert.Null(await ReadAsync(target, OldInstall.PendingId, OldInstall.LeftoverId));
            Assert.Equal(4, await target.CountAsync("vault_entries"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_second_run_skips_what_is_there_and_never_overwrites_it()
    {
        var (target, old) = await SetUpAsync();
        await using var _ = target; await using var __ = old;
        var dir = ImportAccountsTests.Scratch();
        try
        {
            var import = new ImportConnections(target.Data, target.Connection, target.Box);
            await import.RunAsync(old.Connection, ImportAccountsTests.KeyFile(dir), AppId);
            // the person changed one entry in the Remote app meanwhile
            await using (var sql = await SqlTx.BeginAsync(target.Data, CancellationToken.None))
            {
                var (outcome, _) = await VaultStore.PutAsync(sql, target.Box, AppId, OldInstall.MemberId, ConnectionPlanner.KeyOf(OldInstall.SshId), 1, "{\"v\":1,\"name\":\"changed\"}", DateTimeOffset.UtcNow, CancellationToken.None);
                Assert.Equal(VaultStore.Outcome.Done, outcome);
                await sql.CommitAsync(CancellationToken.None);
            }
            var again = await import.RunAsync(old.Connection, ImportAccountsTests.KeyFile(dir), AppId);
            Assert.Equal(new ConnectionsReport(0, 4, 1, 1, 0), again);
            Assert.Equal("changed", (await ReadAsync(target, OldInstall.MemberId, OldInstall.SshId))!.Value.GetProperty("name").GetString());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task The_command_checks_its_call_and_the_app_and_prints_only_counts()
    {
        var (target, old) = await SetUpAsync();
        await using var _ = target; await using var __ = old;
        var dir = ImportAccountsTests.Scratch();
        try
        {
            var stagingFile = Path.Combine(dir, "staging.txt");
            File.WriteAllText(stagingFile, old.Connection);
            var data = Path.Combine(dir, "data");
            Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "secret.key"), Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray()) + "\n");
            string? Env(string name) => name switch { "BASE_DB" => target.Connection, "BASE_DATA" => data, _ => null };
            var key = ImportAccountsTests.KeyFile(dir);

            var o = new StringWriter(); var e = new StringWriter();
            Assert.Equal(2, await ImportConnectionsCommand.RunAsync(["--staging-file", stagingFile, "--old-key", key], Env, o, e));                                   // no --app
            Assert.Equal(2, await ImportConnectionsCommand.RunAsync(["--staging-file", stagingFile, "--old-key", key, "--app", "nope"], Env, o, e));
            Assert.Equal(1, await ImportConnectionsCommand.RunAsync(["--staging-file", stagingFile, "--old-key", key, "--app", Guid.NewGuid().ToString()], Env, o, e));      // not in connected_apps
            Assert.Equal(0, await target.CountAsync("vault_entries"));

            Assert.Equal(0, await ImportConnectionsCommand.RunAsync(["--staging-file", stagingFile, "--old-key", key, "--app", AppId.ToString()], Env, o, e));
            var text = o.ToString();
            Assert.Contains("imported: 4", text); Assert.Contains("skipped (exists): 0", text); Assert.Contains("skipped (no person): 1", text); Assert.Contains("failed decrypt: 1", text);
            Assert.DoesNotContain(OldInstall.HostLoginPassword, text + e);
            Assert.DoesNotContain("192.0.2", text + e);
            Assert.DoesNotContain("Test RDP", text + e);
        }
        finally { Directory.Delete(dir, true); }
    }
}
