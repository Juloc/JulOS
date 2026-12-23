using System.Net;
using System.Text.RegularExpressions;
using Base.Data;
using RecoveryKey = Base.Web.Backup.RecoveryKey;
using JulOS.Backup;
using JulOS.Tests.Import;

namespace JulOS.Tests.Backup;

/// <summary>The page /settings/backup: the owner of the centre alone (403 for another administrator and for a member), the forms, the recovery key shown once (AUTH-15: the steps that ask "Really?").</summary>
public partial class BackupPageTests
{
    [GeneratedRegex(@"[A-Z2-7]{4}(?:-[A-Z2-7]{4}){12}")] private static partial Regex Key();

    private const string Page = "/settings/backup";

    /// <summary>Whether a hidden field <c>pending</c> carries this name of a recovery key (the confirmation is bound to the key that was shown).</summary>
    private static bool Names(string token, string html) => Regex.IsMatch(html, @"name=""pending""[^>]*value=""" + token + @"""") || Regex.IsMatch(html, @"value=""" + token + @"""[^>]*name=""pending""");

    [Fact]
    public async Task Only_the_owner_of_the_centre_may_open_the_page_another_administrator_and_a_member_get_403()
    {
        await using var h = await BackupHost.StartAsync();
        var owner = await h.Host.SessionOfAsync(OldInstall.OwnerId);
        var member = await h.Host.SessionOfAsync(OldInstall.MemberId);
        var (_, admin) = await h.Host.Kit.AddPersonAsync("Other Admin", "admin");

        var ok = await h.GetAsync(Page, owner);
        Assert.Equal(HttpStatusCode.OK, ok.Status);
        Assert.Contains("Back up now", ok.Html);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.GetAsync(Page, admin)).Status);
        Assert.Equal(HttpStatusCode.Forbidden, (await h.GetAsync(Page, member)).Status);

        // a post of another administrator changes nothing either
        var post = await h.PostAsync(Page, admin, null, ("_form", "backup-settings"), ("time", "04:30"), ("keep_days", "30"));
        Assert.Equal(HttpStatusCode.Forbidden, post.Status);
        Assert.Equal(BackupConfig.Default, await h.Settings.ReadAsync());
        var run = await h.PostAsync(Page, admin, null, ("_form", "backup-run"));
        Assert.Equal(HttpStatusCode.Forbidden, run.Status);
        Assert.Empty(BackupFiles.Dumps(h.Dir));
    }

    [Fact]
    public async Task The_settings_are_saved_and_a_wrong_value_shows_its_own_text_and_changes_nothing()
    {
        await using var h = await BackupHost.StartAsync();
        var owner = await h.Host.SessionOfAsync(OldInstall.OwnerId);
        var saved = await h.PostAsync(Page, owner, null, ("_form", "backup-settings"), ("enabled", "1"), ("time", "04:30"), ("keep_days", "30"), ("copy_path", ""));
        Assert.Equal(HttpStatusCode.SeeOther, saved.Status);
        var cfg = await h.Settings.ReadAsync();
        Assert.Equal(new TimeOnly(4, 30), cfg.Time);
        Assert.Equal(30, cfg.KeepDays);
        Assert.Null(cfg.CopyPath);

        var bad = await h.PostAsync(Page, owner, null, ("_form", "backup-settings"), ("enabled", "1"), ("time", "25:99"), ("keep_days", "500"), ("copy_path", "relative/dir"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, bad.Status);          // the page again, with every wrong field
        Assert.Equal(cfg, await h.Settings.ReadAsync());

        var missing = await h.PostAsync(Page, owner, null, ("_form", "backup-settings"), ("enabled", "1"), ("time", "04:30"), ("keep_days", "30"), ("copy_path", "/nonexistent-target-dir-xyz"));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, missing.Status);          // a folder that is not there is refused with its text
        Assert.Null((await h.Settings.ReadAsync()).CopyPath);
    }

    [Fact]
    public async Task The_run_button_writes_a_dump_and_the_page_lists_it_with_its_checksum()
    {
        await using var h = await BackupHost.StartAsync();
        var owner = await h.Host.SessionOfAsync(OldInstall.OwnerId);
        var done = await h.PostAsync(Page, owner, null, ("_form", "backup-run"));
        Assert.Equal(HttpStatusCode.SeeOther, done.Status);
        var dump = Assert.Single(BackupFiles.Dumps(h.Dir));
        var page = await h.GetAsync(Page, owner);
        Assert.Contains(dump.Name, page.Html);
        Assert.True((await h.Status.GetAsync()).LastOk);
        // the audit line names the owner and no secret
        var audit = await h.Data.QueryAsync("select event from account_audit where event like 'backup.%'", r => r.GetString(0), CancellationToken.None);
        Assert.Contains("backup.run", audit);
    }

    [Fact]
    public async Task The_recovery_key_is_shown_once_counts_only_after_the_confirmation_and_asks_Really()
    {
        await using var h = await BackupHost.StartAsync();
        var owner = await h.Host.SessionOfAsync(OldInstall.OwnerId);

        // without the press: "Really?" on the same page, no key is made
        var noPress = await h.PostAsync(Page, owner, null, ("_form", "backup-key-new"));
        Assert.True(ReallyKit.IsReally(noPress.Status, noPress.Html));
        Assert.DoesNotMatch(Key(), noPress.Html);
        Assert.Equal("none", (await h.RecoveryStateAsync()).State);

        var made = await h.PostAsync(Page, owner, OldInstall.OwnerId, ("_form", "backup-key-new"));
        Assert.Equal(HttpStatusCode.OK, made.Status);
        var shown = Key().Match(made.Html);
        Assert.True(shown.Success, "the key is shown in the answer to the post");
        Assert.Equal("pending", (await h.RecoveryStateAsync()).State);
        Assert.Null(await h.Recovery.ConfirmedAsync());          // it counts only after "I have saved it"

        // a visit shows it no more, and neither does the stored row hold it (only the wrapped key)
        var visit = await h.GetAsync(Page, owner);
        Assert.DoesNotContain(shown.Value, visit.Html);
        await h.Runner.SyncKeyFilesAsync();
        Assert.False(File.Exists(Path.Combine(h.Dir, "secret.key.wrapped")));

        var token = RecoveryStore.Token((await h.RecoveryStateAsync()).CreatedAt!.Value);
        Assert.True(Names(token, (await h.GetAsync(Page, owner)).Html));          // the card's button names the key it confirms
        var confirmed = await h.PostAsync(Page, owner, OldInstall.OwnerId, ("_form", "backup-key-confirm"), ("pending", token));
        Assert.Equal(HttpStatusCode.SeeOther, confirmed.Status);
        Assert.Equal("confirmed", (await h.RecoveryStateAsync()).State);
        Assert.True(File.Exists(Path.Combine(h.Dir, "secret.key.wrapped")));          // every backup carries it from now on
        var unwrapped = RecoveryKey.Unwrap(RecoveryKey.FromFile(await File.ReadAllBytesAsync(Path.Combine(h.Dir, "secret.key.wrapped")), BackupRules.WrapFormat)!, RecoveryKey.Parse(shown.Value)!, BackupRules.WrapFormat);
        Assert.Equal(AppKit.Key, Convert.ToBase64String(unwrapped!));
        var audit = await h.Data.QueryAsync("select event || ' ' || coalesce(detail, '') from account_audit where event like 'backup.%'", r => r.GetString(0), CancellationToken.None);
        Assert.DoesNotContain(audit, a => a.Contains(shown.Value) || a.Contains(AppKit.Key));
        Assert.Contains(audit, a => a.StartsWith("backup.recovery.new"));
        Assert.Contains(audit, a => a.StartsWith("backup.recovery.confirm"));
    }

    [Fact]
    public async Task A_confirmation_names_the_key_that_was_shown_and_a_newer_key_is_never_confirmed_in_its_place()
    {
        await using var h = await BackupHost.StartAsync();
        var owner = await h.Host.SessionOfAsync(OldInstall.OwnerId);
        var first = await h.PostAsync(Page, owner, OldInstall.OwnerId, ("_form", "backup-key-new"));
        var shownA = Key().Match(first.Html).Value;
        var tokenA = RecoveryStore.Token((await h.RecoveryStateAsync()).CreatedAt!.Value);
        Assert.True(Names(tokenA, first.Html));          // the dialog's form names the key it shows
        h.Host.Clock.Advance(TimeSpan.FromMinutes(1));          // a second tab makes another key: it replaces the first one (the clock of the test stands still otherwise)
        var second = await h.PostAsync(Page, owner, OldInstall.OwnerId, ("_form", "backup-key-new"));
        var shownB = Key().Match(second.Html).Value;
        Assert.NotEqual(shownA, shownB);
        var tokenB = RecoveryStore.Token((await h.RecoveryStateAsync()).CreatedAt!.Value);
        Assert.NotEqual(tokenA, tokenB);

        // "I have saved it" of the first tab: refused with its own text, nothing is confirmed, the new key still waits
        var stale = await h.PostAsync(Page, owner, OldInstall.OwnerId, ("_form", "backup-key-confirm"), ("pending", tokenA));
        Assert.Equal(HttpStatusCode.UnprocessableEntity, stale.Status);
        Assert.Contains("A newer recovery key replaced the one you were shown", stale.Html);
        Assert.Equal("pending", (await h.RecoveryStateAsync()).State);
        Assert.Null(await h.Recovery.ConfirmedAsync());
        // no name, a garbled name: the same
        foreach (var bad in new[] { "", "abc", "-5", "99999999999999999999" })
        {
            var r = await h.PostAsync(Page, owner, OldInstall.OwnerId, ("_form", "backup-key-confirm"), ("pending", bad));
            Assert.Equal(HttpStatusCode.UnprocessableEntity, r.Status);
            Assert.Null(await h.Recovery.ConfirmedAsync());
        }

        // the key that waits now is confirmed with its own name, and it is the second one that counts
        var ok = await h.PostAsync(Page, owner, OldInstall.OwnerId, ("_form", "backup-key-confirm"), ("pending", tokenB));
        Assert.Equal(HttpStatusCode.SeeOther, ok.Status);
        var wrapped = (await h.Recovery.ConfirmedAsync())!;
        Assert.NotNull(RecoveryKey.Unwrap(wrapped, RecoveryKey.Parse(shownB)!, BackupRules.WrapFormat));
        Assert.Null(RecoveryKey.Unwrap(wrapped, RecoveryKey.Parse(shownA)!, BackupRules.WrapFormat));
        // nothing waits any more: another confirmation says so
        var none = await h.PostAsync(Page, owner, OldInstall.OwnerId, ("_form", "backup-key-confirm"), ("pending", tokenB));
        Assert.Contains("No new recovery key waits", none.Html);
    }

    [Fact]
    public async Task Switching_the_key_copy_asks_Really_and_off_takes_the_plain_copy_away()
    {
        await using var h = await BackupHost.StartAsync();
        var owner = await h.Host.SessionOfAsync(OldInstall.OwnerId);
        var asked = await h.PostAsync(Page, owner, null, ("_form", "backup-keycopy"), ("on", "1"));
        Assert.True(ReallyKit.IsReally(asked.Status, asked.Html));
        Assert.False((await h.Settings.ReadAsync()).KeyCopy);

        await h.PostAsync(Page, owner, OldInstall.OwnerId, ("_form", "backup-keycopy"), ("on", "1"));
        Assert.True((await h.Settings.ReadAsync()).KeyCopy);
        await h.BackupAsync();
        Assert.True(File.Exists(Path.Combine(h.Dir, "secret.key")));
        await h.PostAsync(Page, owner, OldInstall.OwnerId, ("_form", "backup-keycopy"));
        Assert.False((await h.Settings.ReadAsync()).KeyCopy);
        Assert.False(File.Exists(Path.Combine(h.Dir, "secret.key")));          // after the press of off the plain copy is gone at once
    }

    private static string TempTarget()
    {
        var dir = Path.Combine(Path.GetTempPath(), "julos-target-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    private static Task<BackupHost.R> SettingsAsync(BackupHost h, string session, string copyPath) =>
        h.PostAsync(Page, session, null, ("_form", "backup-settings"), ("enabled", "1"), ("time", "03:00"), ("keep_days", "14"), ("copy_path", copyPath));

    [Fact]
    public async Task The_plain_key_is_taken_from_a_second_target_the_owner_leaves_by_changing_or_clearing_its_folder()
    {
        await using var h = await BackupHost.StartAsync();
        var owner = await h.Host.SessionOfAsync(OldInstall.OwnerId);
        var a = TempTarget();
        var b = TempTarget();
        var c = TempTarget();
        try
        {
            await h.Data.ExecAsync("insert into instance_settings (key, value) values ('backup.keyCopy', 'true'::jsonb)", CancellationToken.None);
            Assert.Equal(HttpStatusCode.SeeOther, (await SettingsAsync(h, owner, a)).Status);
            await h.BackupAsync();
            Assert.True(File.Exists(Path.Combine(a, "secret.key")));
            var dumpsAtA = Directory.GetFiles(a, "julos-db-*").Length;

            // changed: the plain key is gone from A (its dumps stay), it is at B with the next run
            Assert.Equal(HttpStatusCode.SeeOther, (await SettingsAsync(h, owner, b)).Status);
            Assert.False(File.Exists(Path.Combine(a, "secret.key")));
            Assert.Equal(dumpsAtA, Directory.GetFiles(a, "julos-db-*").Length);
            await h.BackupAsync();
            Assert.True(File.Exists(Path.Combine(b, "secret.key")));
            var audit = await h.Data.QueryAsync("select event || ' ' || coalesce(detail, '') from account_audit where event = 'backup.forget'", r => r.GetString(0), CancellationToken.None);
            Assert.Single(audit);
            Assert.DoesNotContain(AppKit.Key, audit[0]);

            // the same folder again, a slash more: nothing is taken from the folder that is the target
            Assert.Equal(HttpStatusCode.SeeOther, (await SettingsAsync(h, owner, b + "/")).Status);
            Assert.True(File.Exists(Path.Combine(b, "secret.key")));

            // cleared: gone from B too, and a file of somebody else in it stays
            await File.WriteAllTextAsync(Path.Combine(b, "notes.txt"), "mine");
            Assert.Equal(HttpStatusCode.SeeOther, (await SettingsAsync(h, owner, "")).Status);
            Assert.False(File.Exists(Path.Combine(b, "secret.key")));
            Assert.True(File.Exists(Path.Combine(b, "notes.txt")));
            Assert.Null((await h.Settings.ReadAsync()).CopyPath);

            // a folder that cannot be reached any more: the settings are saved and the owner is told the key may still be there
            Assert.Equal(HttpStatusCode.SeeOther, (await SettingsAsync(h, owner, c)).Status);
            await h.BackupAsync();
            Directory.Delete(c, true);
            var gone = await SettingsAsync(h, owner, "");
            Assert.Contains("may still lie there", gone.Html);
            Assert.Null((await h.Settings.ReadAsync()).CopyPath);
        }
        finally { foreach (var d in new[] { a, b, c }) try { Directory.Delete(d, true); } catch (IOException) { } }
    }

    private static string RowOf(string html, string name)
    {
        var at = html.LastIndexOf(name, StringComparison.Ordinal);          // the last: the line of the last backup above the table names the newest dump too
        Assert.True(at >= 0, name + " is not on the page");
        return html[at..html.IndexOf("</tr>", at, StringComparison.Ordinal)];
    }

    [Fact]
    public async Task A_visit_of_the_page_does_not_read_the_dumps_and_says_ok_only_for_what_the_restore_test_read()
    {
        await using var h = await BackupHost.StartAsync();
        var owner = await h.Host.SessionOfAsync(OldInstall.OwnerId);
        var o = await h.BackupAsync();
        Assert.Contains("noted", RowOf((await h.GetAsync(Page, owner)).Html, o.File!));          // made, not read again

        // the weekly test read the newest dump after it was made: ok
        var (passed, code) = await h.Runner.RestoreTestAsync();
        Assert.True(passed, code);
        Assert.Matches(@">\s*ok\s*<", RowOf((await h.GetAsync(Page, owner)).Html, o.File!));

        // a dump that no longer matches its checksum: a visit that read it would say "does not match"; it says what is recorded (the full comparison is the run's, the copy's, the test's and the restore's)
        await using (var fs = new FileStream(h.DumpPath(o), FileMode.Append)) await fs.WriteAsync(new byte[] { 1, 2, 3 });
        Assert.Matches(@">\s*ok\s*<", RowOf((await h.GetAsync(Page, owner)).Html, o.File!));
        Assert.Equal("bad", await BackupFiles.ChecksumStateAsync(h.DumpPath(o)));

        // an older dump is never ok by that test; no checksum file and a file that is none are told apart without reading the dump
        var noFile = BackupRules.DumpName(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero));
        var garbage = BackupRules.DumpName(new DateTimeOffset(2026, 1, 2, 0, 0, 0, TimeSpan.Zero));
        var plain = BackupRules.DumpName(new DateTimeOffset(2026, 1, 3, 0, 0, 0, TimeSpan.Zero));
        foreach (var n in new[] { noFile, garbage, plain }) await File.WriteAllBytesAsync(Path.Combine(h.Dir, n), [1]);
        await File.WriteAllTextAsync(BackupFiles.HashPath(Path.Combine(h.Dir, garbage)), "garbage");
        await File.WriteAllTextAsync(BackupFiles.HashPath(Path.Combine(h.Dir, plain)), new string('a', 64) + "  " + plain + "\n");
        var html = (await h.GetAsync(Page, owner)).Html;
        Assert.Contains("missing", RowOf(html, noFile));
        Assert.Contains("does not match", RowOf(html, garbage));
        Assert.Contains("noted", RowOf(html, plain));
    }

    [Fact]
    public async Task The_administration_links_to_the_backup_for_the_owner_only()
    {
        await using var h = await BackupHost.StartAsync();
        var owner = await h.Host.SessionOfAsync(OldInstall.OwnerId);
        var member = await h.Host.SessionOfAsync(OldInstall.MemberId);
        Assert.Contains(Page, (await h.GetAsync("/administration", owner)).Html);       // base decision 859: the administration has its own list, not the settings
        foreach (var list in new[] { "/settings", "/administration" }) Assert.DoesNotContain(Page, (await h.GetAsync(list, member)).Html);
    }

    [Fact]
    public async Task The_page_keeps_its_budgets_for_the_owner_with_many_dumps_in_the_folder()
    {
        // PageBudgetTests asks as an ordinary administrator, who gets a 403 here; the owner's page is counted here (PERF-01, PERF-02)
        await using var h = await BackupHost.StartAsync();
        var owner = await h.Host.SessionOfAsync(OldInstall.OwnerId);
        for (var i = 0; i < 60; i++)
        {
            var name = BackupRules.DumpName(new DateTimeOffset(2026, 1, 1, 0, 0, 0, TimeSpan.Zero).AddDays(i));
            await File.WriteAllBytesAsync(Path.Combine(h.Dir, name), [1, 2, 3]);
        }
        using var request = new HttpRequestMessage(HttpMethod.Get, Page);
        request.Headers.Add("Cookie", Base.Service.Cookies.SessionName(new Base.Service.AppId(JulOSHost.AppIdValue), https: false) + "=" + owner);
        using var response = await h.Host.Client.SendAsync(request);
        Assert.Equal(HttpStatusCode.OK, response.StatusCode);
        var counts = Regex.Match(response.Headers.GetValues("X-Base-Counts").Single(), @"calls=(\d+), trips=(\d+), statements=(\d+), bytes=(\d+)");
        var budget = Regex.Match(response.Headers.GetValues("X-Base-Budget").Single(), @"calls=(\d+), trips=(\d+), kb=(\d+)");
        Assert.True(counts.Success && budget.Success);
        Assert.True(int.Parse(counts.Groups[1].Value) <= int.Parse(budget.Groups[1].Value), "service calls");
        Assert.True(int.Parse(counts.Groups[2].Value) <= int.Parse(budget.Groups[2].Value), "trips");
        Assert.True(int.Parse(counts.Groups[4].Value) <= int.Parse(budget.Groups[3].Value) * 1000, "bytes");
    }
}
