using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Backup;
using JulOS.Setup;
using JulOS.Tests.Backup;
using JulOS.Tests.Hub;
using JulOS.Tests.Import;
using JulOS.Tests.Setup;
using JulOS.Tests.Store;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Start;

/// <summary>
/// The steps 3 to 7 of the guided setup after the first account (decision 135): each step's live check (<see cref="ReadSetupProgress"/>), the pages of the steps, the skip of the two optional steps (5 and 6) through the frame of the base, and that
/// everything is the owner's alone. The centre is the made-up imported install; the docker app and Caddy's setup door are the stand-ins of the other tests. Every address, key and name is made up (SEC-06).
/// </summary>
public partial class StartStepsTests
{
    [GeneratedRegex(@"[A-Z2-7]{4}(?:-[A-Z2-7]{4}){12}")] private static partial Regex Key();

    private static async Task<Result<SetupProgress>> ProgressAsync(IssuerHost host, string session)
    {
        await using var scope = host.Kit.App.Services.CreateAsyncScope();
        var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
        rs.Enter();
        rs.SetClient(new ClientInfo(AppKit.Ip, "test agent"));
        await rs.ResolveCallerAsync(session, CancellationToken.None);
        return await rs.Run(scope.ServiceProvider.GetRequiredService<ReadSetupProgress>(), default(None), CancellationToken.None);
    }

    private static async Task<StoreHost> StartAsync(FakeCaddy? caddy = null, bool withIssuer = false, bool alone = true)
    {
        var host = await StoreHost.StartAsync(withIssuer: withIssuer, more: s => { if (caddy is not null) s.AddSingleton(new SetupHttp { Create = _ => new HttpClient(caddy) }); });
        if (caddy is not null)
        {
            var store = host.Links.Centre.Kit.App.Services.GetRequiredService<AppConnectionStore>();
            await using var tx = await SqlTx.BeginAsync(host.Links.Centre.Data, CancellationToken.None);
            Assert.True(await store.SaveAsync(tx, "https://caddy.example.com", "app", "Caddy", "http://caddy-app:8080", CaddySetupTests.Key, ["setup"], "caddy-app", null, null, null, null, null, null, CancellationToken.None));
            await tx.CommitAsync(CancellationToken.None);
        }
        // a fresh install has the owner alone; the imported made-up install has a member as well, who goes (what hangs on the member goes with them)
        if (alone) await host.Links.Centre.Data.ExecAsync("delete from users where id <> $1", CancellationToken.None, OldInstall.OwnerId);
        return host;
    }

    [Fact]
    public async Task Each_step_is_done_by_what_it_did_and_a_fresh_install_has_none_done()
    {
        await using var h = await StartAsync();
        var centre = h.Links.Centre;
        var owner = h.Owner;
        var fresh = await ProgressAsync(centre, owner);
        Assert.True(fresh.Ok, fresh.Error?.Code);
        Assert.Equal(new SetupProgress(false, false, false, false), fresh.Value);

        // 3 address: the choice in the guide
        var home = await h.PostAsync("/start/address?setup=address", ("how", "home"));
        Assert.Equal(HttpStatusCode.SeeOther, home.Status);
        Assert.Equal("/setup/steps?after=address", home.Location);
        Assert.True((await ProgressAsync(centre, owner)).Value.Address);
    }

    [Fact]
    public async Task An_install_older_than_the_guided_setup_is_never_put_into_it()
    {
        await using var h = await StartAsync();
        var centre = h.Links.Centre;
        // a fresh install got no mark: its migration ran before the first account
        Assert.Equal(0, await centre.Data.ScalarAsync<long>("select count(*) from instance_settings where key = 'setup.before_guided'", CancellationToken.None));
        // the migration's own statement on an install with people writes the mark, and only once
        using var stream = typeof(JulOSHost).Assembly.GetManifestResourceStream("migrations/julos/024_setup_before_guided.sql")!;
        var mark = await new StreamReader(stream).ReadToEndAsync();
        await centre.Data.ExecAsync(mark, CancellationToken.None);
        await centre.Data.ExecAsync(mark, CancellationToken.None);
        Assert.Equal(1, await centre.Data.ScalarAsync<long>("select count(*) from instance_settings where key = 'setup.before_guided'", CancellationToken.None));

        var progress = await ProgressAsync(centre, h.Owner);
        Assert.True(progress.Value.BeforeGuided);
        // no step applies: the home is not led to the steps, and no page shows the banner
        var home = await h.GetAsync("/");
        Assert.NotEqual("/setup/steps", home.Location);
        var settings = await h.GetAsync("/settings");
        Assert.Equal(HttpStatusCode.OK, settings.Status);
        Assert.DoesNotContain("/setup/steps", settings.Html);
    }

    [Fact]
    public async Task The_apps_step_starts_the_store_installs_follows_them_and_is_done_by_a_running_install()
    {
        await using var h = await StartAsync(withIssuer: true);          // an install needs the address of the centre (the store says so in words when it is missing)
        var centre = h.Links.Centre;
        var owner = h.Owner;
        Assert.False((await ProgressAsync(centre, owner)).Value.Apps);
        // 4 apps: one tile, one install started the store's own way
        var shown = await h.GetAsync("/start/apps?setup=apps");
        Assert.Equal(HttpStatusCode.OK, shown.Status);
        Assert.Contains("Todo", shown.Html);
        Assert.Contains("Notes", shown.Html);
        Assert.DoesNotContain("Old thing", shown.Html);          // blocked by the docker app
        var none = await h.PostAsync("/start/apps?setup=apps");
        Assert.Contains("Choose at least one app.", none.Html);
        var started = await h.PostAsync("/start/apps?setup=apps", ("app", "todo"), ("app", "notes"));
        Assert.True(started.Status == HttpStatusCode.SeeOther, started.Status + ": " + Regex.Match(started.Html, "class=\"(notice|field-error)[^>]*>.*?</(p|div)>", RegexOptions.Singleline).Value);
        var jobs = Regex.Match(started.Location!, @"jobs=([0-9a-f-]+),([0-9a-f-]+)");
        Assert.True(jobs.Success, started.Location);
        Assert.Equal(2, h.Docker.Requests.Count(r => r.Method == HttpMethod.Post && r.Path.EndsWith("/installs", StringComparison.Ordinal)));
        Assert.True((await ProgressAsync(centre, owner)).Value.Apps);
        var progress = await h.GetAsync(started.Location!);
        Assert.Equal(HttpStatusCode.OK, progress.Status);
        Assert.Contains("You can go on already.", progress.Html);
        var panel = await h.GetAsync("/start/apps/panel?jobs=" + jobs.Groups[1].Value + "," + jobs.Groups[2].Value);
        Assert.Equal(HttpStatusCode.OK, panel.Status);
    }

    [Fact]
    public async Task Without_the_address_of_the_centre_the_apps_step_says_so_and_starts_nothing()
    {
        await using var h = await StartAsync();
        var refused = await h.PostAsync("/start/apps?setup=apps", ("app", "todo"));
        Assert.NotEqual(HttpStatusCode.SeeOther, refused.Status);
        Assert.DoesNotContain(h.Docker.Requests, r => r.Method == HttpMethod.Post);
        Assert.False((await ProgressAsync(h.Links.Centre, h.Owner)).Value.Apps);
    }

    [Fact]
    public async Task The_family_step_shows_the_link_once_and_the_step_is_done_by_the_second_person()
    {
        await using var h = await StartAsync();
        // "Später" skips without the browser's check of the required name (formnovalidate), else a phone refuses the press
        var form = await h.GetAsync("/start/family?setup=family");
        Assert.Matches(@"<button[^>]*value=""skip""[^>]*formnovalidate|<button[^>]*formnovalidate[^>]*value=""skip""", form.Html);
        var invited = await h.PostAsync("/start/family?setup=family", ("name", "ben"));
        Assert.Equal(HttpStatusCode.OK, invited.Status);
        var link = Regex.Match(invited.Html.Replace("<wbr>", ""), @"/invite/[A-Za-z0-9_-]{20,}");          // the base breaks a long line at marks that are never copied
        Assert.True(link.Success, "the link is shown in the answer to the post");
        Assert.Contains("<svg", invited.Html);          // the QR code
        Assert.True((await ProgressAsync(h.Links.Centre, h.Owner)).Value.Family);
        var visit = await h.GetAsync("/start/family?setup=family");
        Assert.DoesNotContain(link.Value, visit.Html.Replace("<wbr>", ""));          // shown once
        var bad = await h.PostAsync("/start/family?setup=family", ("name", "BAD NAME!"));
        Assert.DoesNotContain("/invite/", bad.Html.Replace("<wbr>", ""));
    }

    [Fact]
    public async Task The_domain_goes_to_Caddy_and_the_status_is_a_part_that_asks_again()
    {
        var caddy = new FakeCaddy(CaddySetupTests.Key);
        await using var h = await StartAsync(caddy);
        var bad = await h.PostAsync("/start/address?setup=address", ("how", "domain"), ("domain", "not a domain"));
        Assert.NotEqual(HttpStatusCode.SeeOther, bad.Status);
        Assert.Null(caddy.Domain);

        var done = await h.PostAsync("/start/address?setup=address", ("how", "domain"), ("domain", "Example.test"), ("provider", ""));
        Assert.Equal(HttpStatusCode.SeeOther, done.Status);
        Assert.Equal("example.test", caddy.Domain);
        Assert.Equal("names", caddy.Mode);
        Assert.Equal(["os", "docker", "caddy"], caddy.Labels);
        Assert.True((await ProgressAsync(h.Links.Centre, h.Owner)).Value.Address);

        var page = await h.GetAsync("/start/address?setup=address");
        Assert.Contains("DNS found", page.Html);
        Assert.Contains("/start/address/status", page.Html);
        var part = await h.GetAsync("/start/address/status");
        Assert.Equal(HttpStatusCode.OK, part.Status);

        // the domain is fixed once it works: back to "only at home" is refused then (and allowed before, see the test of the correction)
        caddy.Dns = "seen"; caddy.Cert = "issued"; caddy.Route = "live";
        var back = await h.PostAsync("/start/address?setup=address", ("how", "home"));
        Assert.NotEqual(HttpStatusCode.SeeOther, back.Status);
        Assert.Contains("works already", back.Html);
    }

    [Fact]
    public async Task The_domain_step_asks_Really_and_nothing_goes_to_caddy_before_the_press()
    {
        var caddy = new FakeCaddy(CaddySetupTests.Key);
        await using var h = await StartAsync(caddy);
        var page = await h.GetAsync("/start/address?setup=address");
        Assert.Contains("name=\"_confirms\"", page.Html);          // the button of the form is the confirmation
        Assert.Contains("Caddy is given your domain and the first names once", page.Html);
        var unpressed = await h.Links.PostAsync("/start/address?setup=address", h.Owner, null, ("how", "domain"), ("domain", "example.test"), ("provider", ""));
        Assert.True(ReallyKit.IsReally(unpressed.Status, unpressed.Html), "the question comes back on the same page");
        Assert.Null(caddy.Domain);
        Assert.DoesNotContain(caddy.Requests, r => r.Method == HttpMethod.Post);
        var pressed = await h.Links.PostAsync("/start/address?setup=address", h.Owner, OldInstall.OwnerId, ("how", "domain"), ("domain", "example.test"), ("provider", ""));
        Assert.Equal(HttpStatusCode.SeeOther, pressed.Status);
        Assert.Equal("example.test", caddy.Domain);
    }

    [Fact]
    public async Task A_failed_domain_shows_the_form_again_with_the_values_kept_and_the_owner_may_go_back_home_until_it_works()
    {
        var caddy = new FakeCaddy(CaddySetupTests.Key);
        await using var h = await StartAsync(caddy);
        Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync("/start/address?setup=address", ("how", "domain"), ("domain", "example.test"), ("provider", "netcup"), ("token_customer_number", "10001"), ("token_api_key", "key-made-up"), ("token_api_password", "password-made-up-0001"))).Status);
        Assert.Equal("wildcard", caddy.Mode);
        caddy.Dns = "wrong_address"; caddy.Cert = "failed"; caddy.ApplyError = ("setup_failed", "Text of the other server");

        var page = await h.GetAsync("/start/address?setup=address");
        Assert.Contains("Try again", page.Html);
        Assert.Matches("name=\"domain\"[^>]*value=\"example.test\"|value=\"example.test\"[^>]*name=\"domain\"", page.Html);          // the domain is kept
        Assert.DoesNotContain("password-made-up-0001", page.Html);          // the DNS access never comes back (SEC)
        Assert.DoesNotContain("key-made-up", page.Html);
        Assert.DoesNotContain("Text of the other server", page.Html);          // Caddy's own text never reaches the page

        // "try again" goes to the door: Caddy holds the setup and takes it once, the text says where it is changed; nothing is made up
        var again = await h.PostAsync("/start/address?setup=address", ("how", "domain"), ("do", "retry"), ("domain", "example.test"), ("provider", ""));
        Assert.NotEqual(HttpStatusCode.SeeOther, again.Status);
        Assert.Contains("The domain is set up already", again.Html);

        // while it does not work the owner may go back to "only at home"
        var home = await h.PostAsync("/start/address?setup=address", ("how", "home"));
        Assert.Equal(HttpStatusCode.SeeOther, home.Status);
        Assert.Equal("home", (await h.Links.Centre.Data.QueryAsync("select value #>> '{}' from instance_settings where key = 'setup.address'", r => r.GetString(0), CancellationToken.None)).Single());
    }

    [Fact]
    public async Task A_setup_in_caddy_for_another_domain_is_told_and_never_shown_as_the_owners()
    {
        var caddy = new FakeCaddy(CaddySetupTests.Key);
        await using var h = await StartAsync(caddy);
        Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync("/start/address?setup=address", ("how", "domain"), ("domain", "mine.test"), ("provider", ""))).Status);
        var data = h.Links.Centre.Data;

        // the guide's domain is another one than the one Caddy holds
        await data.ExecAsync("update instance_settings set value = to_jsonb('other.test'::text) where key = 'setup.domain'", CancellationToken.None);
        var page = await h.GetAsync("/start/address?setup=address");
        Assert.Contains("Caddy already has a setup for mine.test", page.Html);
        Assert.DoesNotContain("DNS found", page.Html);

        // and a press for a domain Caddy does not hold is refused with that word, the choice is not saved for it
        await data.ExecAsync("update instance_settings set value = to_jsonb('home'::text) where key = 'setup.address'", CancellationToken.None);
        var other = await h.PostAsync("/start/address?setup=address", ("how", "domain"), ("domain", "third.test"), ("provider", ""));
        Assert.NotEqual(HttpStatusCode.SeeOther, other.Status);
        Assert.Contains("Caddy already has a setup for another domain", other.Html);
        Assert.Equal("home", (await data.QueryAsync("select value #>> '{}' from instance_settings where key = 'setup.address'", r => r.GetString(0), CancellationToken.None)).Single());
    }

    [Theory]
    [InlineData("setup_failed", "err.setup.failed")]
    [InlineData("setup_done", "err.setup.done")]
    [InlineData("setup.unreachable", "err.setup.unreachable")]
    [InlineData("invalid_domain", "err.setup.invalid_domain")]
    [InlineData("surprise_code <b>x</b>", "err.setup.unknown")]
    [InlineData("../../x", "err.setup.unknown")]
    [InlineData("setup_", "err.setup.unknown")]
    [InlineData("", "err.setup.unknown")]
    public void The_text_of_a_code_comes_only_from_the_known_list_and_never_from_foreign_text(string code, string key) =>
        Assert.Equal(key, JulOS.Start.DomainPanel.TextKey(code));

    [Fact]
    public async Task The_generic_text_for_an_unknown_code_exists_in_both_languages_and_a_known_code_shows_its_own_text()
    {
        var caddy = new FakeCaddy(CaddySetupTests.Key);
        await using var h = await StartAsync(caddy);
        await h.PostAsync("/start/address?setup=address", ("how", "domain"), ("domain", "example.test"), ("provider", ""));
        caddy.ApplyError = ("surprise_code", "Text of the other server");          // the integration keeps only a known code; the panel checks again
        var page = await h.GetAsync("/start/address/status");
        Assert.Contains("Caddy could not do the setup.", page.Html);
        Assert.DoesNotContain("surprise_code", page.Html);
        Assert.DoesNotContain("Text of the other server", page.Html);
        var dir = Path.Combine(AppContext.BaseDirectory, "..", "..", "..", "..", "..", "src", "JulOS", "Texts");
        foreach (var lang in new[] { "en", "de" })
            Assert.Contains(await File.ReadAllLinesAsync(Path.Combine(dir, lang + ".txt")), l => l.StartsWith("err.setup.unknown = ", StringComparison.Ordinal));
    }

    [Fact]
    public async Task One_press_of_the_apps_step_starts_at_most_six_installs_and_says_the_rest_waits()
    {
        await using var h = await StartAsync(withIssuer: true);
        for (var i = 0; i < 6; i++) h.Docker.Catalog.Add(("extra" + i, "Extra " + i, "1.0.0", false, "home", 0, null));          // 9 apps in all
        var ids = new[] { "todo", "notes", "extra0", "extra1", "extra2", "extra3", "extra4", "extra5" };
        var started = await h.PostAsync("/start/apps?setup=apps", [.. ids.Select(id => ("app", id))]);
        Assert.Equal(HttpStatusCode.SeeOther, started.Status);
        Assert.Equal(6, h.Docker.Requests.Count(r => r.Method == HttpMethod.Post && r.Path.EndsWith("/installs", StringComparison.Ordinal)));
        Assert.Contains("rest=2", started.Location);
        var page = await h.GetAsync(started.Location!);
        Assert.Contains("One press starts at most 6 apps. 2 more are waiting", page.Html);
    }

    [Fact]
    public async Task A_provider_Caddy_does_not_support_is_not_offered_and_a_missing_token_is_refused()
    {
        var caddy = new FakeCaddy(CaddySetupTests.Key);
        await using var h = await StartAsync(caddy);
        var page = await h.GetAsync("/start/address?setup=address");
        Assert.Contains("netcup", page.Html);
        Assert.DoesNotContain("cloudflare", page.Html, StringComparison.OrdinalIgnoreCase);
        Assert.DoesNotContain("desec", page.Html, StringComparison.OrdinalIgnoreCase);
        var empty = await h.PostAsync("/start/address?setup=address", ("how", "domain"), ("domain", "example.test"), ("provider", "netcup"));
        Assert.NotEqual(HttpStatusCode.SeeOther, empty.Status);
        Assert.Null(caddy.Domain);
    }

    [Fact]
    public async Task The_backup_step_is_done_only_by_the_confirmed_key_and_a_key_that_was_not_ticked_does_not_count()
    {
        await using var b = await BackupHost.StartAsync();
        var owner = await b.Host.SessionOfAsync(OldInstall.OwnerId);
        const string page = "/start/backup?setup=backup";
        Assert.False((await ProgressAsync(b.Host, owner)).Value.Backup);

        var made = await b.PostAsync(page, owner, OldInstall.OwnerId);
        Assert.Equal(HttpStatusCode.OK, made.Status);
        var key = Key().Match(made.Html);
        Assert.True(key.Success, "the key is shown in the answer to the post");
        Assert.False((await ProgressAsync(b.Host, owner)).Value.Backup);
        Assert.DoesNotContain(key.Value, (await b.GetAsync(page, owner)).Html);          // shown once
        var token = RecoveryStore.Token((await b.RecoveryStateAsync()).CreatedAt!.Value);

        var unticked = await b.PostAsync(page, owner, OldInstall.OwnerId, ("do", "confirm"), ("pending", token));
        Assert.Equal(HttpStatusCode.SeeOther, unticked.Status);
        Assert.StartsWith("/start/backup", unticked.Location);
        Assert.False((await ProgressAsync(b.Host, owner)).Value.Backup);

        var ticked = await b.PostAsync(page, owner, OldInstall.OwnerId, ("do", "confirm"), ("pending", token), ("saved", "1"));
        Assert.Equal(HttpStatusCode.SeeOther, ticked.Status);
        Assert.Equal("/setup/steps?after=backup", ticked.Location);
        Assert.True((await ProgressAsync(b.Host, owner)).Value.Backup);
    }

    [Fact]
    public async Task The_certificate_is_offered_only_when_the_start_package_left_one_and_never_a_private_key()
    {
        await using var b = await BackupHost.StartAsync();
        var owner = await b.Host.SessionOfAsync(OldInstall.OwnerId);
        const string address = "/start/address/certificate";
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync(address, owner)).Status);
        var file = Path.Combine(b.DataDir, ReadSetupAddress.CertificateFile);
        await File.WriteAllTextAsync(file, "-----BEGIN CERTIFICATE-----\nMIIBmadeup\n-----END CERTIFICATE-----\n");
        var ok = await b.GetAsync(address, owner);
        Assert.Equal(HttpStatusCode.OK, ok.Status);
        Assert.Contains("BEGIN CERTIFICATE", ok.Html);
        await File.WriteAllTextAsync(file, "-----BEGIN CERTIFICATE-----\nx\n-----END CERTIFICATE-----\n" + Marker("BEGIN") + "y\n" + Marker("END"));
        Assert.Equal(HttpStatusCode.NotFound, (await b.GetAsync(address, owner)).Status);
    }

    [Fact]
    public async Task The_two_optional_steps_are_skipped_through_the_frame_and_stay_not_done()
    {
        await using var h = await StartAsync();
        // the address cannot be put off (the first step of the four); the other three can, and then the end card of the frame offers them again
        Assert.Equal(HttpStatusCode.SeeOther, (await h.PostAsync("/start/address?setup=address", ("how", "home"))).Status);
        foreach (var key in new[] { "apps", "backup", "family" })
        {
            var skipped = await h.PostAsync("/setup/steps", ("do", "skip"), ("key", key));
            Assert.Equal(HttpStatusCode.SeeOther, skipped.Status);
        }
        var progress = (await ProgressAsync(h.Links.Centre, h.Owner)).Value;
        Assert.False(progress.Apps);
        Assert.False(progress.Backup);
        Assert.False(progress.Family);
        var steps = await h.GetAsync("/setup/steps");
        Assert.Contains("/start/backup", steps.Html);          // the end card offers it again
        Assert.Contains("/start/family", steps.Html);
    }

    [Fact]
    public async Task The_steps_are_the_owners_alone_another_administrator_and_a_member_are_refused()
    {
        await using var h = await StartAsync(alone: false);
        var (_, admin) = await h.Links.Centre.Kit.AddPersonAsync("Other Admin", "admin");
        string[] pages = ["/start/address", "/start/address/status", "/start/address/certificate", "/start/apps", "/start/apps/panel", "/start/backup", "/start/family"];
        foreach (var page in pages)
        {
            Assert.True(HttpStatusCode.Forbidden == (await h.GetAsync(page, h.Member)).Status, "member: " + page);
            Assert.True(HttpStatusCode.Forbidden == (await h.GetAsync(page, admin)).Status, "other administrator: " + page);
        }
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Links.PostAsync("/start/family", h.Member, null, ("name", "eve"))).Status);
        // another administrator may add people in the base, not in this step: refused before anything is written
        var people = (await h.Links.Centre.Data.QueryAsync("select count(*)::int from users", r => r.GetInt32(0), CancellationToken.None)).Single();
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Links.PostAsync("/start/family", admin, null, ("name", "eve"))).Status);
        Assert.Equal(people, (await h.Links.Centre.Data.QueryAsync("select count(*)::int from users", r => r.GetInt32(0), CancellationToken.None)).Single());
        Assert.Equal(HttpStatusCode.Forbidden, (await h.Links.PostAsync("/start/apps", admin, null, ("app", "todo"))).Status);
        Assert.DoesNotContain(h.Docker.Requests, r => r.Method == HttpMethod.Post);
        var asMember = await ProgressAsync(h.Links.Centre, h.Member);
        Assert.False(asMember.Ok);
        var asAdmin = await ProgressAsync(h.Links.Centre, admin);
        Assert.False(asAdmin.Ok);
    }

    /// <summary>A made-up key marker, built from pieces so no key header stands in the repository.</summary>
    private static string Marker(string side) => "-----" + side + " PRIV" + "ATE KEY-----\n";
}
