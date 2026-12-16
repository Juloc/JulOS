using Base.Data;
using JulOS.Setup;

namespace JulOS.Tests.Setup;

/// <summary>The command <c>setup-domain</c>: the first-start way to Caddy's setup door (what the nightly test of the start package calls): names mode only, the key opened from where <c>setup-key</c> sealed it, refused once an account exists for the start and not for the status.</summary>
public class SetupDomainCommandTests
{
    private const string Origin = "https://caddy.example.com", Inner = "http://caddy-app:8080";

    private static async Task<AppKit> StartWithKeyAsync()
    {
        var kit = await AppKit.StartAsync(background: false);
        var file = Path.Combine(Path.GetTempPath(), "julos-setupdomain-" + Guid.NewGuid().ToString("N"));
        await File.WriteAllTextAsync(file, CaddySetupTests.Key);
        try
        {
            var exit = await SetupKeyCommand.RunAsync(["--app", "caddy", "--key-file", file, "--origin", Origin, "--inner", Inner], Env(kit), new StringWriter(), new StringWriter());
            Assert.Equal(0, exit);
        }
        finally { File.Delete(file); }
        return kit;
    }

    private static Func<string, string?> Env(AppKit kit) => name => name switch { "BASE_DB" => kit.Connection, "BASE_SECRET_KEY" => AppKit.Key, _ => null };

    private static async Task<(int Exit, string Out, string Err)> RunAsync(AppKit kit, FakeCaddy fake, params string[] args)
    {
        var (o, e) = (new StringWriter(), new StringWriter());
        var exit = await SetupDomainCommand.RunAsync(args, Env(kit), o, e, new SetupHttp { Create = _ => new HttpClient(fake) });
        return (exit, o.ToString(), e.ToString());
    }

    [Fact]
    public async Task It_hands_over_the_names_with_the_sealed_key_and_prints_how_far_each_is()
    {
        await using var kit = await StartWithKeyAsync();
        var fake = new FakeCaddy(CaddySetupTests.Key);
        var (exit, output, err) = await RunAsync(kit, fake, "--domain", "example.test", "--mode", "names", "--name", "os=julos:8080", "--name", "docker=docker-app:8080+protected");
        Assert.Equal((0, "setup-domain: started\n", ""), (exit, output, err));
        var post = fake.Requests.Single();
        Assert.Equal(CaddySetupTests.Key, post.Bearer);
        Assert.Equal([false, true], post.Body.GetProperty("names").EnumerateArray().Select(n => n.GetProperty("protected").GetBoolean()));

        (fake.Cert, fake.Route) = ("issued", "live");
        var status = await RunAsync(kit, fake, "--status");
        Assert.Equal((0, "os.example.test seen issued live\ndocker.example.test seen issued live\n", ""), (status.Exit, status.Out, status.Err));
        fake.ApplyError = ("setup_failed", "x");
        Assert.EndsWith("error setup_failed\n", (await RunAsync(kit, fake, "--status")).Out);
    }

    [Fact]
    public async Task Caddys_refusal_is_a_code_and_a_second_call_is_setup_done()
    {
        await using var kit = await StartWithKeyAsync();
        var fake = new FakeCaddy(CaddySetupTests.Key);
        Assert.Contains("not_started", (await RunAsync(kit, fake, "--status")).Err);
        Assert.Contains("invalid_domain", (await RunAsync(kit, fake, "--domain", "nodots", "--mode", "names", "--name", "os=julos:8080")).Err);
        Assert.Equal(0, (await RunAsync(kit, fake, "--domain", "example.test", "--mode", "names", "--name", "os=julos:8080")).Exit);
        Assert.Contains("setup_done", (await RunAsync(kit, fake, "--domain", "example.test", "--mode", "names", "--name", "os=julos:8080")).Err);
    }

    [Fact]
    public async Task Starting_is_refused_once_an_account_exists_but_the_status_is_not()
    {
        await using var kit = await StartWithKeyAsync();
        var fake = new FakeCaddy(CaddySetupTests.Key);
        Assert.Equal(0, (await RunAsync(kit, fake, "--domain", "example.test", "--mode", "names", "--name", "os=julos:8080")).Exit);
        await kit.Data.ExecAsync("insert into users (id, name, password_hash, totp_secret) values ($1, 'first-person', 'x', 'x')", CancellationToken.None, Guid.NewGuid());
        var refused = await RunAsync(kit, fake, "--domain", "example.org", "--mode", "names", "--name", "os=julos:8080");
        Assert.Equal(1, refused.Exit);
        Assert.Contains("already_set_up", refused.Err);
        Assert.Single(fake.Requests);
        Assert.Equal(0, (await RunAsync(kit, fake, "--status")).Exit);
    }

    [Fact]
    public async Task Without_a_stored_key_a_wrong_call_and_a_wildcard_nothing_is_sent()
    {
        await using var bare = await AppKit.StartAsync(background: false);
        var fake = new FakeCaddy(CaddySetupTests.Key);
        Assert.Contains("setup.off", (await RunAsync(bare, fake, "--status")).Err);
        await using var kit = await StartWithKeyAsync();
        Assert.Equal(2, (await RunAsync(kit, fake, "--domain", "example.test", "--mode", "wildcard", "--name", "os=julos:8080")).Exit);
        Assert.Equal(2, (await RunAsync(kit, fake, "--domain", "example.test", "--mode", "names")).Exit);
        Assert.Equal(2, (await RunAsync(kit, fake, "--status", "--domain", "example.test")).Exit);
        Assert.Equal(2, (await RunAsync(kit, fake, "--bogus")).Exit);
        Assert.Empty(fake.Requests);
    }
}
