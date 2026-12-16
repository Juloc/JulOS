using Base.Accounts;
using Base.Data;
using Microsoft.Extensions.DependencyInjection;
using JulOS.Setup;

namespace JulOS.Tests.Setup;

/// <summary>The command <c>setup-key</c> of the start package: the key of Caddy's setup door is read from a file, sealed as every key of another app is, found again by the base's <see cref="AppConnections"/>, and refused once any account exists. Every address and key here is made up (SEC-06).</summary>
public class SetupKeyTests
{
    private const string Origin = "https://caddy.example.com", Inner = "http://caddy-app:8080";

    private static async Task<(int Exit, string Out, string Err)> RunAsync(AppKit kit, string? keyText, params string[] more)
    {
        var dir = Path.Combine(Path.GetTempPath(), "julos-setupkey-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        try
        {
            var file = Path.Combine(dir, "key");
            if (keyText is not null) await File.WriteAllTextAsync(file, keyText);
            var args = more.Length > 0 ? more : ["--app", "caddy", "--key-file", file, "--origin", Origin, "--inner", Inner];
            var (o, e) = (new StringWriter(), new StringWriter());
            var exit = await SetupKeyCommand.RunAsync(args, name => name switch { "BASE_DB" => kit.Connection, "BASE_SECRET_KEY" => AppKit.Key, _ => null }, o, e);
            return (exit, o.ToString(), e.ToString());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task The_key_is_sealed_and_the_base_opens_it_for_the_address_of_caddy()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (exit, output, err) = await RunAsync(kit, CaddySetupTests.Key + "\n");
        Assert.Equal((0, "setup-key: ok\n", ""), (exit, output, err));

        var sealedText = await kit.Data.ScalarAsync<string>("select key_sealed from app_connections", CancellationToken.None);
        Assert.DoesNotContain(CaddySetupTests.Key, sealedText);
        var opened = await kit.App.Services.GetRequiredService<AppConnections>().GetAsync(Origin);
        Assert.NotNull(opened);
        Assert.Equal((CaddySetupTests.Key, Inner), (opened.Key, opened.Base));
        Assert.Equal(["setup"], opened.Scopes);
        Assert.Equal("app", await kit.Data.ScalarAsync<string>("select kind from app_connections", CancellationToken.None));
        // the history says that it happened, and never the key
        var history = await kit.Data.ScalarAsync<string>("select string_agg(event || ' ' || coalesce(detail, ''), ' ') from account_audit where event = 'setup.key.store'", CancellationToken.None);
        Assert.NotNull(history);
        Assert.DoesNotContain(CaddySetupTests.Key, history);
    }

    [Fact]
    public async Task Once_an_account_exists_no_key_is_stored()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        await kit.Data.ExecAsync("insert into users (id, name, password_hash, totp_secret) values ($1, 'first-person', 'x', 'x')", CancellationToken.None, Guid.NewGuid());
        var (exit, output, err) = await RunAsync(kit, CaddySetupTests.Key);
        Assert.Equal(1, exit);
        Assert.Equal("", output);
        Assert.Contains("already_set_up", err);
        Assert.DoesNotContain(CaddySetupTests.Key, err);
        Assert.Equal(0, await kit.Data.ScalarAsync<long>("select count(*) from app_connections", CancellationToken.None));
    }

    [Theory]
    [InlineData("short")]
    [InlineData("has a space inside it, and is long enough to be a key of the right length")]
    [InlineData("")]
    public async Task A_key_that_is_not_of_the_form_of_the_start_package_is_refused(string key)
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var (exit, _, err) = await RunAsync(kit, key);
        Assert.Equal(1, exit);
        Assert.Contains("setup.bad_key", err);
        Assert.Equal(0, await kit.Data.ScalarAsync<long>("select count(*) from app_connections", CancellationToken.None));
    }

    [Fact]
    public async Task A_missing_file_an_unknown_app_and_bad_addresses_write_nothing()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        var file = Path.Combine(Path.GetTempPath(), "julos-setupkey-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(file, CaddySetupTests.Key);
        try
        {
            Assert.Contains("key_file", (await RunAsync(kit, null)).Err);
            Assert.Contains("setup.unknown_app", (await RunAsync(kit, null, "--app", "docker-app", "--key-file", file, "--origin", Origin, "--inner", Inner)).Err);
            Assert.Contains("invalid", (await RunAsync(kit, null, "--app", "caddy", "--key-file", file, "--origin", "http://caddy.example.com", "--inner", Inner)).Err);
            Assert.Contains("invalid", (await RunAsync(kit, null, "--app", "caddy", "--key-file", file, "--origin", Origin, "--inner", "ftp://caddy-app")).Err);
            Assert.Equal(0, await kit.Data.ScalarAsync<long>("select count(*) from app_connections", CancellationToken.None));
        }
        finally { File.Delete(file); }
    }

    [Fact]
    public async Task A_wrong_call_exits_with_two()
    {
        await using var kit = await AppKit.StartAsync(background: false);
        Assert.Equal(2, (await RunAsync(kit, null, "--app", "caddy")).Exit);
        Assert.Equal(2, (await RunAsync(kit, null, "--bogus")).Exit);
    }
}
