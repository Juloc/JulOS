using System.Net;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Backup;
using JulOS.Diagnose;
using JulOS.Errors;
using JulOS.Tests.Backup;
using JulOS.Tests.Import;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Diagnose;

/// <summary>
/// The diagnose page on the imported made-up install: the owner of the centre alone (a 403 for another administrator and for a member, on the page, the parts, the detail and every post and service), the head with
/// correct German plurals and a 24 hour clock, the groups of errors with their badges, the detail with its two clear buttons. Every name, address and frame is made up (SEC-06).
/// </summary>
public partial class DiagnosePageTests
{
    private const string Page = "/settings/diagnose";

    [GeneratedRegex(@"\b\d{1,2}:\d{2}\s?(AM|PM)\b", RegexOptions.IgnoreCase)] private static partial Regex TwelveHour();

    private static string Cookie(string session) => Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: false) + "=" + session;

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> GetAsync(BackupHost h, string path, string session, string lang = "de")
    {
        using var request = new HttpRequestMessage(HttpMethod.Get, path);
        request.Headers.Add("Cookie", Cookie(session));
        request.Headers.Add("Accept-Language", lang);
        using var response = await h.Host.Client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.Location?.OriginalString);
    }

    private static async Task<(HttpStatusCode Status, string Html, string? Location)> PostAsync(BackupHost h, string path, string session, params (string, string)[] fields)
    {
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(fields.Select(f => new KeyValuePair<string, string>(f.Item1, f.Item2))) };
        request.Headers.Add("Cookie", Cookie(session));
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("X-Base", "1");
        request.Headers.Add("Accept-Language", "de");
        using var response = await h.Host.Client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.Location?.OriginalString);
    }

    /// <summary>The press of the question's button as the browser sends it: the page is read and its form's token and purpose (<c>_confirms</c>) are posted back, without the header of a script.</summary>
    private static async Task<(HttpStatusCode Status, string Html, string? Location)> PressAsync(BackupHost h, string path, string session)
    {
        var page = await GetAsync(h, path, session);
        string? Hidden(string name) => Regex.Match(page.Html, "<input[^>]*name=\"" + name + "\"[^>]*value=\"([^\"]*)\"") is { Success: true } m ? System.Net.WebUtility.HtmlDecode(m.Groups[1].Value) : null;
        var body = new List<KeyValuePair<string, string>> { new("_token", Hidden("_token")!) };
        if (Hidden("_confirms") is { } purpose) body.Add(new("_confirms", purpose));
        using var request = new HttpRequestMessage(HttpMethod.Post, path) { Content = new FormUrlEncodedContent(body) };
        request.Headers.Add("Cookie", Cookie(session));
        request.Headers.Add("Origin", "http://localhost");
        request.Headers.Add("Accept-Language", "de");
        using var response = await h.Host.Client.SendAsync(request);
        return (response.StatusCode, await response.Content.ReadAsStringAsync(), response.Headers.Location?.OriginalString);
    }

    private static async Task<Guid> LinkAsync(BackupHost h, string name, string origin, string storeApp, bool revoked = false)
    {
        var id = Guid.NewGuid();
        await h.Data.ExecAsync("insert into connected_apps (id, origin, name, return_uri, scopes, key_hash, linked_at, revoked_at, client_id, base_url) values ($1, $2, $3, $4, $5, $6, now() - interval '3 days', $7, 'app', $8)", CancellationToken.None,
            id, origin, name, origin + "/connect/back", new[] { "report" }, "hash-" + id.ToString("N"), revoked ? DateTimeOffset.UtcNow.AddDays(-1) : null, OldInstall.IssuerAddress);
        await h.Data.ExecAsync("insert into app_links (connected_app_id, app_id, origin, linked_at) values ($1, $2, $3, now() - interval '3 days')", CancellationToken.None, id, storeApp, origin);
        return id;
    }

    private static Task GroupAsync(BackupHost h, Guid app, string fingerprint, long count, string seenAgo, string type = "System.TimeoutException") =>
        h.Data.ExecAsync("insert into app_errors (app_id, fingerprint, kind, type, path, frames, app_version, base_version, first_seen, last_seen, count) values ($1, $2, 'exception', $3, '/events', $4, '1.1.0', '2.0.1', now() - interval '8 days', now() - $5::interval, $6)", CancellationToken.None,
            app, fingerprint, type, new[] { "Calendar.Events.Load:12", "Calendar.Pages.EventsPage.Define:40" }, seenAgo, count);

    [Fact]
    public async Task Only_the_owner_of_the_centre_reaches_the_page_its_parts_the_detail_and_the_services()
    {
        await using var h = await BackupHost.StartAsync();
        var owner = await h.Host.SessionOfAsync(OldInstall.OwnerId);
        var member = await h.Host.SessionOfAsync(OldInstall.MemberId);
        var (_, admin) = await h.Host.Kit.AddPersonAsync("Other Admin", "admin");
        var app = await LinkAsync(h, "Calendar", "https://calendar.example.com", "calendar");
        await GroupAsync(h, app, "0123456789abcdef", 14, "2 hours");
        var paths = new[] { Page, DiagnoseVersionsPart.Address, "/settings/diagnose/errors/" + app.ToString("D") + "/0123456789abcdef" };

        foreach (var path in paths) Assert.Equal(HttpStatusCode.OK, (await GetAsync(h, path, owner)).Status);
        foreach (var path in paths)
        {
            Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(h, path, admin)).Status);
            Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(h, path, member)).Status);
        }

        // a post of another administrator changes nothing
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(h, Page, admin, ("_form", "diag-backup-run"))).Status);
        Assert.Empty(BackupFiles.Dumps(h.Dir));
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(h, paths[2], admin, ("_form", "diag-clear-app"))).Status);
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from app_errors", CancellationToken.None));

        // the services refuse a member and an administrator who is not the owner by their own check, too
        foreach (var user in new[] { OldInstall.MemberId, OldInstall.OwnerId })
        {
            var session = await h.Host.SessionOfAsync(user);
            await using var scope = h.Host.Kit.App.Services.CreateAsyncScope();
            var requests = scope.ServiceProvider.GetRequiredService<RequestScope>();
            await requests.ResolveCallerAsync(session, CancellationToken.None);
            var result = await requests.Run(scope.ServiceProvider.GetRequiredService<ReadDiagnose>(), default(None), CancellationToken.None);
            if (user == OldInstall.OwnerId) Assert.True(result.Ok); else Assert.False(result.Ok);
        }
    }

    [Fact]
    public async Task The_head_has_german_plurals_a_24_hour_clock_and_says_all_good_when_nothing_needs_the_owner()
    {
        await using var h = await BackupHost.StartAsync();
        var owner = await h.Host.SessionOfAsync(OldInstall.OwnerId);
        // a fresh install with the recovery key kept: the daily backup is on and has not run: one thing needs the owner
        await KeyAsync(h, confirmed: true);
        var one = (await GetAsync(h, Page, owner)).Html;
        Assert.Contains("1 Ding braucht dich", one);
        Assert.DoesNotContain("1 Dinge", one);

        // a link taken back with nothing in its place needs a look: "Neu verbinden" and "Entfernen"
        var old = await LinkAsync(h, "Notes", "https://notes.example.com", "notes", revoked: true);
        var cut = (await GetAsync(h, Page, owner)).Html;
        Assert.Contains("2 Dinge brauchen dich", cut);
        Assert.Contains("Getrennt", cut);
        Assert.Contains("/store/notes/connect", cut);          // "Neu verbinden" leads to the store's connect
        Assert.Contains("/settings/diagnose/links/" + old.ToString("D") + "/remove", cut);

        // a live link of the same app makes the old one a leftover: information, no longer counted
        await LinkAsync(h, "Notes", "https://notes2.example.com", "notes");
        var replaced = (await GetAsync(h, Page, owner)).Html;
        Assert.Contains("1 Ding braucht dich", replaced);
        Assert.Contains("Ersetzt", replaced);
        Assert.DoesNotContain("/store/notes/connect", replaced);

        // a failed restore test is a second thing
        await h.Data.ExecAsync("insert into backup_status (id, restore_at, restore_ok) values (true, now() - interval '1 hour', false) on conflict (id) do update set restore_at = excluded.restore_at, restore_ok = false", CancellationToken.None);
        var two = (await GetAsync(h, Page, owner)).Html;
        Assert.Contains("2 Dinge brauchen dich", two);
        Assert.DoesNotContain("1 Dinge", two);
        Assert.DoesNotMatch(TwelveHour(), two);
        Assert.DoesNotMatch(@"\d{4}-\d{2}-\d{2},", two);          // never the ISO date, the short one of the family
        Assert.Matches(@"\d{2}\.\d{2}\., <time[^>]*>\d{2}:\d{2}</time>", two);

        // the backup ran well: the owner has nothing to do, the head says so
        await h.Data.ExecAsync("delete from connected_apps", CancellationToken.None);
        await h.Data.ExecAsync("insert into backup_status (id, last_at, last_file, last_bytes, last_ok) values (true, now() - interval '1 hour', 'x.dump', 2048, true) on conflict (id) do update set last_at = excluded.last_at, last_ok = true, last_bytes = 2048, restore_ok = null, restore_at = null", CancellationToken.None);
        var ok = (await GetAsync(h, Page, owner)).Html;
        Assert.Contains("Alles in Ordnung", ok);
        Assert.DoesNotContain("brauchen dich", ok);
        Assert.Matches(@"\b\d{2}:\d{2}\b", ok);
        Assert.Contains("2 KB", ok);

        // the domains and certificates are Caddy's: no cards of JulOS's own, one quiet line while Caddy tells no widget; it is not counted
        Assert.DoesNotContain("Domain &amp; DNS", ok);
        Assert.DoesNotContain("Startpaket", ok);
        Assert.Contains("Proxy-Status", ok);

        // the recovery key not confirmed is the one thing left, with the way to the backup page
        await KeyAsync(h, confirmed: false);
        var key = (await GetAsync(h, Page, owner)).Html;
        Assert.Contains("1 Ding braucht dich", key);
        Assert.Contains("Wiederherstellungsschlüssel", key);
        Assert.Contains("href=\"/settings/backup\"", key);
    }

    private static Task KeyAsync(BackupHost h, bool confirmed) => confirmed
        ? h.Data.ExecAsync("insert into backup_recovery (id, wrapped, created_at, confirmed_at) values (true, '\\x00'::bytea, now(), now()) on conflict (id) do update set wrapped = excluded.wrapped, confirmed_at = now()", CancellationToken.None)
        : h.Data.ExecAsync("delete from backup_recovery", CancellationToken.None);

    [Fact]
    public async Task The_groups_show_their_badge_new_rare_or_fixed_and_open_their_detail()
    {
        await using var h = await BackupHost.StartAsync();
        var owner = await h.Host.SessionOfAsync(OldInstall.OwnerId);
        var app = await LinkAsync(h, "Calendar", "https://calendar.example.com", "calendar");
        await GroupAsync(h, app, "aaaaaaaaaaaaaaaa", 14, "2 hours", "System.TimeoutException");
        await GroupAsync(h, app, "bbbbbbbbbbbbbbbb", 3, "20 hours", "System.FormatException");
        await GroupAsync(h, app, "cccccccccccccccc", 1, "6 days", "System.InvalidOperationException");

        var html = (await GetAsync(h, Page, owner)).Html;
        Assert.Matches(@"System\.TimeoutException.*?Neu", html.Replace("\n", " "));
        Assert.Matches(@"System\.FormatException.*?Selten", html.Replace("\n", " "));
        Assert.Matches(@"System\.InvalidOperationException.*?Behoben", html.Replace("\n", " "));
        Assert.Contains("14 mal", html);
        Assert.Contains("/settings/diagnose/errors/" + app.ToString("D") + "/aaaaaaaaaaaaaaaa", html);
        Assert.Contains("4 Dinge brauchen dich", html);          // new and rare count, plus the backup that has not run and the recovery key not confirmed; the fixed one does not

        var detail = await GetAsync(h, "/settings/diagnose/errors/" + app.ToString("D") + "/aaaaaaaaaaaaaaaa", owner);
        Assert.Equal(HttpStatusCode.OK, detail.Status);
        Assert.Contains("Calendar.Events.Load:12", detail.Html);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(h, "/settings/diagnose/errors/" + app.ToString("D") + "/dddddddddddddddd", owner)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(h, "/settings/diagnose/errors/" + Guid.NewGuid().ToString("D") + "/aaaaaaaaaaaaaaaa", owner)).Status);
    }

    [Fact]
    public async Task Remove_asks_first_takes_a_live_key_back_and_deletes_the_link_for_the_owner_alone()
    {
        await using var h = await BackupHost.StartAsync();
        var owner = await h.Host.SessionOfAsync(OldInstall.OwnerId);
        var (_, admin) = await h.Host.Kit.AddPersonAsync("Other Admin", "admin");
        var cut = await LinkAsync(h, "Notes", "https://notes.example.com", "notes", revoked: true);
        var live = await LinkAsync(h, "Files (test)", "https://files-test.example.com", "files-test");
        await GroupAsync(h, live, "0123456789abcdef", 2, "2 hours");

        var ask = await GetAsync(h, DiagnoseRemovePage.For(cut), owner);
        Assert.Equal(HttpStatusCode.OK, ask.Status);
        Assert.Contains("Verbindung entfernen", ask.Html);
        Assert.Contains("https://notes.example.com", ask.Html);
        Assert.Equal(HttpStatusCode.Forbidden, (await GetAsync(h, DiagnoseRemovePage.For(cut), admin)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await PostAsync(h, DiagnoseRemovePage.For(cut), admin)).Status);
        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(h, DiagnoseRemovePage.For(Guid.NewGuid()), owner)).Status);

        Assert.True(ReallyKit.IsReally((await PostAsync(h, DiagnoseRemovePage.For(cut), owner)).Status, (await PostAsync(h, DiagnoseRemovePage.For(cut), owner)).Html));          // a post that no press confirmed is asked again
        var done = await PressAsync(h, DiagnoseRemovePage.For(cut), owner);
        Assert.Equal(HttpStatusCode.SeeOther, done.Status);
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from connected_apps where id = $1", CancellationToken.None, cut));

        // a live link: the question says the key stops; the removal takes it back and its reports go with the row
        Assert.Contains("gilt sofort nicht mehr", (await GetAsync(h, DiagnoseRemovePage.For(live), owner)).Html);
        Assert.Equal(HttpStatusCode.SeeOther, (await PressAsync(h, DiagnoseRemovePage.For(live), owner)).Status);
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from connected_apps where id = $1", CancellationToken.None, live));
        Assert.Equal(0, await h.Data.ScalarAsync<long>("select count(*) from app_errors where app_id = $1", CancellationToken.None, live));
        Assert.Equal(2, await h.Data.ScalarAsync<long>("select count(*) from account_audit where event = 'link.remove'", CancellationToken.None));
    }

    [Fact]
    public async Task The_detail_clears_one_group_or_all_groups_of_the_app_and_never_those_of_another()
    {
        await using var h = await BackupHost.StartAsync();
        var owner = await h.Host.SessionOfAsync(OldInstall.OwnerId);
        var app = await LinkAsync(h, "Calendar", "https://calendar.example.com", "calendar");
        var other = await LinkAsync(h, "Notes", "https://notes.example.com", "notes");
        await GroupAsync(h, app, "aaaaaaaaaaaaaaaa", 14, "2 hours");
        await GroupAsync(h, app, "bbbbbbbbbbbbbbbb", 3, "20 hours");
        await GroupAsync(h, other, "aaaaaaaaaaaaaaaa", 2, "3 hours");
        var address = "/settings/diagnose/errors/" + app.ToString("D") + "/aaaaaaaaaaaaaaaa";

        var one = await PostAsync(h, address, owner, ("_form", "diag-clear-group"));
        Assert.Equal(HttpStatusCode.SeeOther, one.Status);
        Assert.Equal(Page, one.Location);
        Assert.Equal(2, await h.Data.ScalarAsync<long>("select count(*) from app_errors", CancellationToken.None));
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from app_errors where app_id = $1 and fingerprint = 'aaaaaaaaaaaaaaaa'", CancellationToken.None, other));

        Assert.Equal(HttpStatusCode.NotFound, (await GetAsync(h, address, owner)).Status);          // the group is gone: its detail says so

        var all = await PostAsync(h, "/settings/diagnose/errors/" + app.ToString("D") + "/bbbbbbbbbbbbbbbb", owner, ("_form", "diag-clear-app"));
        Assert.Equal(HttpStatusCode.SeeOther, all.Status);
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from app_errors", CancellationToken.None));
        Assert.Equal(1, await h.Data.ScalarAsync<long>("select count(*) from app_errors where app_id = $1", CancellationToken.None, other));
    }

    [Fact]
    public async Task The_proxy_card_is_caddys_own_widget_framed_at_its_address()
    {
        await using var h = await BackupHost.StartAsync();
        var owner = await h.Host.SessionOfAsync(OldInstall.OwnerId);
        await LinkAsync(h, "Caddy", "https://caddy.example.com", "caddy");
        var services = h.Host.Kit.App.Services;
        await services.GetRequiredService<JulOS.Desktop.DeskMemory>().LoadAsync(services.GetRequiredService<Npgsql.NpgsqlDataSource>(), CancellationToken.None);
        using var about = System.Text.Json.JsonDocument.Parse("""[{"id":"status","name":{"en":"Proxy status","de":"Proxy-Status"},"sizes":["1x1","2x1"],"path":"/widgets/status"}]""");
        services.GetRequiredService<JulOS.Desktop.AboutMemory>().Set("https://caddy.example.com", about.RootElement.Clone());

        var html = (await GetAsync(h, Page, owner)).Html;
        Assert.Contains("src=\"https://caddy.example.com/widgets/status?size=2x1\"", html);
        Assert.DoesNotContain("sobald es mit JulOS verbunden ist", html);
        Assert.DoesNotContain("Domain &amp; DNS", html);
    }

    [Fact]
    public async Task The_versions_part_answers_without_apps_with_the_versions_of_julos()
    {
        await using var h = await BackupHost.StartAsync();
        var owner = await h.Host.SessionOfAsync(OldInstall.OwnerId);
        var versions = (await GetAsync(h, DiagnoseVersionsPart.Address, owner)).Html;
        Assert.Contains("JulOS", versions);
        Assert.Contains("Basis", versions);
    }
}
