using Base.Data;
using JulOS.Links;

namespace JulOS.Tests.Links;

/// <summary>The command <c>install-code</c> of the start package: it prints only the code, makes the rights and settings the link needs on a server without an owner, and refuses what the owner's code refuses. Every address here is made up (SEC-06).</summary>
public class StartCodeTests
{
    private const string Hub = "https://julos.example.com", Docker = "https://docker.example.com";

    private static async Task<(int Exit, string Out, string Err)> RunAsync(AppKit kit, params string[] args)
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        var exit = await StartCodeCommand.RunAsync(args, name => name == "BASE_DB" ? kit.Connection : null, o, e);
        return (exit, o.ToString(), e.ToString());
    }

    [Fact]
    public async Task The_code_is_printed_alone_and_the_settings_and_rights_are_made()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (exit, output, err) = await RunAsync(kit, "--app", "docker-app", "--origin", Docker, "--hub", Hub, "--hub-inner", "http://julos:8080");
        Assert.Equal(0, exit);
        Assert.Equal("", err);
        var code = output.Trim();
        Assert.StartsWith(LinkRules.CodePrefix, code);
        Assert.DoesNotContain('\n', code);

        var row = (await kit.Data.QueryAsync("select origin, app_id, scopes, issued_by, created_by, hash from app_install_codes", r => (r.GetString(0), r.GetString(1), r.GetFieldValue<string[]>(2), r.IsDBNull(3), r.IsDBNull(4), r.GetString(5)), CancellationToken.None)).Single();
        Assert.Equal((Docker, "docker-app"), (row.Item1, row.Item2));
        Assert.Contains("install", row.Item3);
        Assert.Contains("signin", row.Item3);
        Assert.NotEqual(code, row.Item6);          // only the hash is stored
        Assert.Equal(Hub, await kit.Data.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'oidc.issuer'", CancellationToken.None));
        Assert.Equal(Docker, await kit.Data.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'store.dockerapp_origin'", CancellationToken.None));
        Assert.Equal("http://julos:8080", await kit.Data.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'store.hub_inner'", CancellationToken.None));
    }

    [Fact]
    public async Task A_newer_code_takes_the_place_and_the_caddy_app_gets_no_install_right()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var caddy = "https://caddy.example.com";
        var first = await RunAsync(kit, "--app", "caddy-app", "--origin", caddy, "--hub", Hub);
        var second = await RunAsync(kit, "--app", "caddy-app", "--origin", caddy, "--hub", Hub);
        Assert.Equal((0, 0), (first.Exit, second.Exit));
        Assert.NotEqual(first.Out, second.Out);
        var scopes = await kit.Data.ScalarAsync<string[]>("select scopes from app_install_codes", CancellationToken.None);          // one row: the older code is gone
        Assert.DoesNotContain("install", scopes!);
        Assert.Equal(0, await kit.Data.ScalarAsync<long>("select count(*) from instance_settings where key = 'store.dockerapp_origin'", CancellationToken.None));
    }

    [Theory]
    [InlineData("--app", "caddy-app", "--origin", "http://caddy.example.com", "--hub", Hub)]
    [InlineData("--app", "caddy-app", "--origin", Hub, "--hub", Hub)]
    [InlineData("--app", "caddy-app", "--origin", "https://caddy.example.com", "--hub", "not an address")]
    public async Task What_the_owners_code_refuses_is_refused_and_nothing_is_written(params string[] args)
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (exit, output, err) = await RunAsync(kit, args);
        Assert.Equal(1, exit);
        Assert.Equal("", output);
        Assert.StartsWith("install-code: nothing was made:", err);
        Assert.Equal(0, await kit.Data.ScalarAsync<long>("select count(*) from app_install_codes", CancellationToken.None));
    }

    [Fact]
    public async Task A_wrong_call_exits_with_two()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        Assert.Equal(2, (await RunAsync(kit, "--app", "docker-app")).Exit);
        Assert.Equal(2, (await RunAsync(kit, "--bogus")).Exit);
    }

    private static async Task<(int Exit, string Out, string Err)> RefusedAsync(AppKit kit, params string[] args)
    {
        var r = await RunAsync(kit, args);
        Assert.Equal(1, r.Exit);
        Assert.Equal("", r.Out);
        Assert.Equal(0, await kit.Data.ScalarAsync<long>("select count(*) from app_install_codes", CancellationToken.None));
        return r;
    }

    [Fact]
    public async Task Once_an_account_exists_no_code_is_made()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        await kit.Data.ExecAsync("insert into users (id, name, password_hash, totp_secret) values ($1, 'first-person', 'x', 'x')", CancellationToken.None, Guid.NewGuid());
        var r = await RefusedAsync(kit, "--app", "docker-app", "--origin", Docker, "--hub", Hub);
        Assert.Contains("already_set_up", r.Err);
        Assert.Equal(0, await kit.Data.ScalarAsync<long>("select count(*) from instance_settings where key in ('oidc.issuer', 'store.dockerapp_origin')", CancellationToken.None));
    }

    [Fact]
    public async Task A_saved_address_of_the_centre_or_of_the_docker_app_is_not_replaced()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        Assert.Equal(0, (await RunAsync(kit, "--app", "docker-app", "--origin", Docker, "--hub", Hub)).Exit);
        await kit.Data.ExecAsync("delete from app_install_codes", CancellationToken.None);
        Assert.Contains("start.hub_differs", (await RefusedAsync(kit, "--app", "caddy-app", "--origin", "https://caddy.example.com", "--hub", "https://other.example.com")).Err);
        Assert.Contains("start.docker_differs", (await RefusedAsync(kit, "--app", "docker-app", "--origin", "https://docker2.example.com", "--hub", Hub)).Err);
        Assert.Equal(Docker, await kit.Data.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'store.dockerapp_origin'", CancellationToken.None));
    }
}
