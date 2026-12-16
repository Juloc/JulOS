using System.Text.Json;
using Base.Accounts;
using JulOS.Setup;

namespace JulOS.Tests.Setup;

/// <summary>The client of Caddy's setup door against a stand-in that follows Caddy's contract (<see cref="FakeCaddy"/>): the body it sends, the Bearer, the answers it reads, and every failure as one fixed code. No database. Every address and key is made up (SEC-06).</summary>
public class CaddySetupTests
{
    public const string Key = "0123456789abcdef0123456789abcdef0123456789abcdef0123456789abcdef", Base = "http://caddy-app:8080";

    private static (CaddySetup Client, FakeCaddy Fake, AppConnection Connection) Make(string? sent = null)
    {
        var fake = new FakeCaddy(Key);
        return (new CaddySetup(new SetupHttp { Create = _ => new HttpClient(fake) }, null), fake, new AppConnection("https://caddy.example.com", Base, sent ?? Key, ["setup"]));
    }

    private static SetupRequest Names(params string[] labels) => new("example.test", SetupModes.Names, null, [.. labels.Select(l => new SetupName(l, l + "-app:8080", l == "docker"))]);

    private static async Task<string> CodeOfAsync(Func<Task> call)
    {
        var e = await Assert.ThrowsAsync<CaddySetupException>(call);
        return e.Code;
    }

    [Fact]
    public async Task The_post_carries_the_body_of_the_contract_and_the_key_as_bearer()
    {
        var (client, fake, caddy) = Make();
        await client.StartAsync(caddy, Names("os", "docker"), CancellationToken.None);
        var seen = Assert.Single(fake.Requests);
        Assert.Equal((HttpMethod.Post, "/api/apps/v1/setup/domain", Key), (seen.Method, seen.Path, seen.Bearer));
        Assert.Equal("example.test", seen.Body.GetProperty("domain").GetString());
        Assert.Equal("names", seen.Body.GetProperty("mode").GetString());
        Assert.False(seen.Body.TryGetProperty("provider", out _));
        var names = seen.Body.GetProperty("names").EnumerateArray().ToList();
        Assert.Equal(["os", "docker"], names.Select(n => n.GetProperty("label").GetString()));
        Assert.Equal([false, true], names.Select(n => n.GetProperty("protected").GetBoolean()));
        Assert.Equal("os-app:8080", names[0].GetProperty("upstream").GetString());
    }

    [Fact]
    public async Task A_wildcard_setup_carries_the_provider_and_its_token_as_the_provider_names_it()
    {
        var (client, fake, caddy) = Make();
        var token = new Dictionary<string, string> { ["customer_number"] = "12345", ["api_key"] = "k-throwaway", ["api_password"] = "p-throwaway" };
        await client.StartAsync(caddy, new("example.test", SetupModes.Wildcard, new("netcup", token), [new("os", "julos:8080", false)]), CancellationToken.None);
        var provider = fake.Requests[0].Body.GetProperty("provider");
        Assert.Equal("netcup", provider.GetProperty("kind").GetString());
        Assert.Equal("12345", provider.GetProperty("token").GetProperty("customer_number").GetString());
        Assert.Equal("p-throwaway", provider.GetProperty("token").GetProperty("api_password").GetString());
    }

    [Fact]
    public async Task The_get_is_404_before_the_post_and_then_tells_each_name()
    {
        var (client, fake, caddy) = Make();
        Assert.Equal("not_started", await CodeOfAsync(() => client.ReadAsync(caddy, CancellationToken.None)));
        await client.StartAsync(caddy, Names("os", "docker", "caddy"), CancellationToken.None);

        var first = await client.ReadAsync(caddy, CancellationToken.None);
        Assert.Equal(("example.test", "names", null), (first.Domain, first.Mode, first.Error));
        Assert.Equal(["os.example.test", "docker.example.test", "caddy.example.test"], first.Steps.Select(s => s.Name));
        Assert.All(first.Steps, s => Assert.Equal(("seen", "waiting", "waiting"), (s.Dns, s.Cert, s.Route)));

        (fake.Cert, fake.Route) = ("issued", "live");
        Assert.All((await client.ReadAsync(caddy, CancellationToken.None)).Steps, s => Assert.Equal(("seen", "issued", "live"), (s.Dns, s.Cert, s.Route)));
        fake.Dns = "wrong_address";
        Assert.All((await client.ReadAsync(caddy, CancellationToken.None)).Steps, s => Assert.Equal("wrong_address", s.Dns));
    }

    [Fact]
    public async Task A_failed_apply_is_told_as_one_code_never_as_the_text_of_the_other_server()
    {
        var (client, fake, caddy) = Make();
        await client.StartAsync(caddy, Names("os"), CancellationToken.None);
        fake.ApplyError = ("some_new_code", "<script>a text that must not travel</script>");
        Assert.Equal("setup_failed", (await client.ReadAsync(caddy, CancellationToken.None)).Error);
        fake.ApplyError = ("name_refused", "x");
        Assert.Equal("name_refused", (await client.ReadAsync(caddy, CancellationToken.None)).Error);
    }

    [Theory]
    [InlineData("invalid_domain", "bad", SetupModes.Names)]
    [InlineData("invalid_mode", "example.test", "other")]
    [InlineData("provider_required", "example.test", SetupModes.Wildcard)]
    public async Task The_refusals_of_the_door_come_back_as_their_codes(string expected, string domain, string mode)
    {
        var (client, _, caddy) = Make();
        Assert.Equal(expected, await CodeOfAsync(() => client.StartAsync(caddy, new(domain, mode, null, [new("os", "julos:8080", false)]), CancellationToken.None)));
    }

    [Fact]
    public async Task Names_a_provider_and_a_second_post_are_refused_with_their_codes()
    {
        var (client, _, caddy) = Make();
        Assert.Equal("invalid_names", await CodeOfAsync(() => client.StartAsync(caddy, new("example.test", SetupModes.Names, null, []), CancellationToken.None)));
        Assert.Equal("invalid_names", await CodeOfAsync(() => client.StartAsync(caddy, Names("os", "os"), CancellationToken.None)));
        Assert.Equal("provider_unsupported", await CodeOfAsync(() => client.StartAsync(caddy, new("example.test", SetupModes.Wildcard, new("cloudflare", new Dictionary<string, string>()), [new("os", "julos:8080", false)]), CancellationToken.None)));
        Assert.Equal("invalid_token", await CodeOfAsync(() => client.StartAsync(caddy, new("example.test", SetupModes.Wildcard, new("netcup", new Dictionary<string, string>()), [new("os", "julos:8080", false)]), CancellationToken.None)));
        await client.StartAsync(caddy, Names("os"), CancellationToken.None);
        Assert.Equal("setup_done", await CodeOfAsync(() => client.StartAsync(caddy, Names("os"), CancellationToken.None)));
    }

    [Fact]
    public async Task A_wrong_key_a_server_that_is_down_and_a_bad_answer_are_codes_of_ours()
    {
        var (client, fake, caddy) = Make();
        var wrong = caddy with { Key = "ffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffffff" };
        Assert.Equal("setup_unauthorized", await CodeOfAsync(() => client.StartAsync(wrong, Names("os"), CancellationToken.None)));
        Assert.Equal("setup_unauthorized", await CodeOfAsync(() => client.ReadAsync(wrong, CancellationToken.None)));

        fake.Reachable = false;
        Assert.Equal("setup_unreachable", await CodeOfAsync(() => client.ReadAsync(caddy, CancellationToken.None)));
        fake.Reachable = true;

        await client.StartAsync(caddy, Names("os"), CancellationToken.None);
        foreach (var bad in new[] { "not json", "[]", """{"domain":"example.test","mode":"names"}""", """{"domain":"example.test","mode":"names","steps":[{"name":"a"}]}""" })
        {
            fake.RawGet = bad;
            Assert.Equal("setup_bad_answer", await CodeOfAsync(() => client.ReadAsync(caddy, CancellationToken.None)));
        }
    }

    [Fact]
    public async Task An_answer_that_never_ends_is_cut_off_at_the_limit()
    {
        var (client, fake, caddy) = Make();
        await client.StartAsync(caddy, Names("os"), CancellationToken.None);
        fake.RawGet = "{\"domain\":\"" + new string('a', CaddySetup.MaxBytes) + "\"}";
        Assert.Equal("setup_bad_answer", await CodeOfAsync(() => client.ReadAsync(caddy, CancellationToken.None)));
    }

    [Fact]
    public async Task A_state_word_that_is_not_a_plain_word_is_shown_as_unknown()
    {
        var (client, fake, caddy) = Make();
        await client.StartAsync(caddy, Names("os"), CancellationToken.None);
        fake.Dns = "<b>x</b>";
        Assert.Equal("unknown", (await client.ReadAsync(caddy, CancellationToken.None)).Steps[0].Dns);
    }

    [Fact]
    public void The_body_is_valid_json_with_text_that_needs_escaping()
    {
        var body = CaddySetup.Body(new("example.test", SetupModes.Names, null, [new("os", "a\"b:8080", true)]));
        Assert.Equal("a\"b:8080", JsonDocument.Parse(body).RootElement.GetProperty("names")[0].GetProperty("upstream").GetString());
    }

    [Fact]
    public void Every_code_of_the_door_has_a_text_in_both_languages()
    {
        foreach (var file in new[] { "en", "de" })
        {
            using var stream = typeof(JulOSHost).Assembly.GetManifestResourceStream("texts/" + file + ".txt")!;
            var texts = new StreamReader(stream).ReadToEnd().Split('\n');
            foreach (var code in SetupCodes.Known)
            {
                var key = "err.setup." + (code.StartsWith("setup_", StringComparison.Ordinal) ? code["setup_".Length..] : code);
                Assert.Contains(texts, l => l.StartsWith(key + " = ", StringComparison.Ordinal));
            }
        }
    }
}
