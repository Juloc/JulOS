using System.Text.Json;
using Base.Data;
using Base.Web.Settings;
using JulOS.Import;
using Target = JulOS.Tests.Import.ImportAccountsTests.Target;

namespace JulOS.Tests.Import;

/// <summary>Step 9b: the settings of the old JulOS. The map names every key once, a value passes the new rule or is reported, a person gets only their own, and a copy without the tables still imports.</summary>
public class ImportSettingsTests
{
    private static readonly SettingRules Rules = SettingsMap.RulesOf(JulOSHost.Options);

    private static JsonElement Json(string text) => JsonDocument.Parse(text).RootElement.Clone();

    [Fact]
    public void Every_old_key_is_named_once_and_every_target_has_a_rule_in_the_host()
    {
        Assert.Equal(SettingsMap.Entries.Count, SettingsMap.Entries.Select(e => (e.Scope, e.Key)).Distinct().Count());
        Assert.All(SettingsMap.Entries, e => Assert.False(string.IsNullOrWhiteSpace(e.Why), e.Key));
        // the keys the old code wrote (SettingsRules.Keys, the SecurityConfig and the other instance keys, read from its source on 2026-12-10) are all in the map
        string[] person = ["keybar", "theme", "lang", "files", "appearance", "touch", "dock.pins", "desktop.icons", "apps.library", "hostActions"];
        string[] instance = ["oidc.issuer", "oidc.owner", "security.trustedProxies", "security.allowedHosts", "security.stepUp", "security.confirmMode", "security.filesWrite", "security.filesPreviewMb",
            "backup.copyKey", "backup.recovery", "backup.recoveryPending", "modules.switches", "family.embed", "mcp.enabled", "ai.link", "ai.link.pending"];
        Assert.All(person, k => Assert.NotNull(SettingsMap.Find(SettingScope.Person, k)));
        Assert.All(instance, k => Assert.NotNull(SettingsMap.Find(SettingScope.Instance, k)));
        Assert.Equal(person.Length + instance.Length, SettingsMap.Entries.Count);

        // a carried value ends in a setting the new JulOS has: every target a conversion can name has a rule for its scope
        string[] personTargets = ["lang", "scheme", "accent", "desk.dock"];
        Assert.All(personTargets, k => Assert.NotNull(Rules.Find(SettingScope.Person, k)));
        Assert.NotNull(Rules.Find(SettingScope.Instance, "proxy.trusted"));
        // and the map's own text names them
        Assert.All(SettingsMap.Entries.Where(e => e.Fate == SettingFate.Carry), e => Assert.False(string.IsNullOrEmpty(e.Target)));
    }

    [Fact]
    public void The_conversions_carry_what_has_a_place_and_read_nothing_else()
    {
        var theme = SettingsMap.Convert(SettingScope.Person, "theme", Json("""{"seed":"#336699","scheme":"dark"}"""));
        Assert.Equal(["scheme", "accent"], theme.Candidates.Select(c => c.Key));
        var defaultSeed = SettingsMap.Convert(SettingScope.Person, "theme", Json("""{"seed":"#9A67EA","scheme":"auto"}"""));
        Assert.Equal(["scheme"], defaultSeed.Candidates.Select(c => c.Key));                  // the old default colour is not a choice
        var system = SettingsMap.Convert(SettingScope.Person, "theme", Json("""{"seed":"system","scheme":"light"}"""));
        Assert.Equal(["scheme"], system.Candidates.Select(c => c.Key));
        var look = SettingsMap.Convert(SettingScope.Person, "appearance", Json("""{"accent":"#abcdef","bg":"aurora","bgv":3,"dim":20,"dock":{"mode":"always","size":"l","side":"right"},"icons":{"size":"l"}}"""));
        Assert.Equal(["accent", "desk.dock"], look.Candidates.Select(c => c.Key));
        Assert.Equal("right", look.Candidates[1].Value.GetString());
        Assert.Empty(SettingsMap.Convert(SettingScope.Person, "appearance", Json("""{"bg":"aurora"}""")).Candidates);
        Assert.NotNull(SettingsMap.Convert(SettingScope.Person, "lang", Json("[]")).Problem);
        Assert.NotNull(SettingsMap.Convert(SettingScope.Instance, "security.trustedProxies", Json("[]")).Problem);          // old: trust nobody; new: empty means the private networks
        Assert.NotNull(SettingsMap.Convert(SettingScope.Instance, "security.trustedProxies", Json("\"10.0.0.0/8\"")).Problem);
        Assert.Equal(["192.0.2.1"], SettingsMap.Convert(SettingScope.Instance, "security.trustedProxies", Json("[\"192.0.2.1\"]")).Candidates.Select(c => c.Value[0].GetString()!));
    }

    [Fact]
    public void The_plan_goes_through_the_new_rules_lists_what_they_refuse_and_gives_each_person_their_own()
    {
        var a = Guid.NewGuid(); var b = Guid.NewGuid(); var gone = Guid.NewGuid();
        var old = new OldSettings(
            [new("security.trustedProxies", """["192.0.2.0/24","not an address"]"""), new("security.stepUp", """{"enabled":false,"minutes":0}"""), new("oidc.owner", "\"x\""), new("unknown.one", "1")],
            [new(a, "lang", """{"lang":"en"}"""), new(a, "theme", """{"seed":"#336699","scheme":"dark"}"""), new(a, "appearance", """{"accent":"#ABCDEF"}"""),
             new(b, "lang", """{"lang":"klingon"}"""), new(b, "theme", """{"seed":"#9a67ea","scheme":"light"}"""), new(b, "keybar", "{}"), new(b, "mystery", "1"), new(gone, "lang", """{"lang":"de"}""")],
            2);
        var plan = SettingsPlanner.Make(old, new HashSet<Guid> { a, b }, Rules);

        // instance: the proxy list has one bad entry, so the rule refuses the whole value and nothing is written
        Assert.DoesNotContain(plan.Writes, w => w.UserId is null);
        Assert.Contains(plan.Instance.Refused, r => r.OldKey == "security.trustedProxies" && r.NewKey == "proxy.trusted");
        Assert.Equal(["security.stepUp"], plan.Instance.Dropped.Select(d => d.Key));
        Assert.Equal(["oidc.owner"], plan.Instance.Already.Select(d => d.Key));
        Assert.Equal(["unknown.one"], plan.Instance.Unknown.Select(d => d.Key));
        Assert.Equal((4, 0, 4), (plan.Instance.Old, plan.Instance.Carried, plan.Instance.Skipped));

        // person a: the appearance's accent wins over the theme's seed, lower case (the rule's form), the scheme and the language are carried
        string? Of(Guid p, string key) => plan.Writes.SingleOrDefault(w => w.UserId == p && w.Key == key)?.Json;
        Assert.Equal("\"en\"", Of(a, "lang"));
        Assert.Equal("\"dark\"", Of(a, "scheme"));
        Assert.Equal("\"#abcdef\"", Of(a, "accent"));
        // person b: the wrong language is refused (not written), the scheme is carried, the old default colour is no choice
        Assert.Null(Of(b, "lang"));
        Assert.Equal("\"light\"", Of(b, "scheme"));
        Assert.Null(Of(b, "accent"));
        Assert.Contains(plan.Person.Refused, r => r.OldKey == "lang" && r.NewKey == "lang" && r.Count == 1);
        Assert.Equal(["mystery"], plan.Person.Unknown.Select(d => d.Key));
        Assert.Equal(["keybar"], plan.Person.Dropped.Select(d => d.Key));
        // nothing of one person is written for the other, and the person who is not carried gets nothing
        Assert.DoesNotContain(plan.Writes, w => w.UserId == gone);
        Assert.Equal(1, plan.Person.OfPeopleNotCarried);
        Assert.Equal(8, plan.Person.Old);
        Assert.Equal(2, plan.Wallpapers);
        Assert.All(plan.Writes, w => Assert.NotNull(Rules.Find(w.UserId is null ? SettingScope.Instance : SettingScope.Person, w.Key)));
    }

    [Fact]
    public async Task The_import_writes_each_persons_settings_to_that_person_and_reports_the_rest()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        await old.AddSettingsAsync();
        await using var target = await Target.CreateAsync();
        var dir = ImportAccountsTests.Scratch();
        try
        {
            var report = await target.Importer().RunAsync(old.Connection, ImportAccountsTests.KeyFile(dir));
            Assert.All(report.Counts, c => Assert.True(c.Matches, c.Table));

            async Task<string?> Person(Guid id, string key) => await target.Data.ScalarAsync<string>("select value::text from user_settings where user_id = $1 and key = $2", CancellationToken.None, id, key);
            Assert.Equal("\"en\"", await Person(OldInstall.OwnerId, "lang"));
            Assert.Equal("\"dark\"", await Person(OldInstall.OwnerId, "scheme"));
            Assert.Equal("\"#abcdef\"", await Person(OldInstall.OwnerId, "accent"));
            Assert.Equal("\"left\"", await Person(OldInstall.OwnerId, "desk.dock"));
            Assert.Null(await Person(OldInstall.OwnerId, "keybar"));
            // the member's own: the wrong language is not written, the scheme is, and nothing of the owner's colour reaches them
            Assert.Null(await Person(OldInstall.MemberId, "lang"));
            Assert.Equal("\"light\"", await Person(OldInstall.MemberId, "scheme"));
            Assert.Null(await Person(OldInstall.MemberId, "accent"));
            Assert.Equal(0, await target.Data.ScalarAsync<long>("select count(*) from user_settings where user_id = $1", CancellationToken.None, OldInstall.PendingId));
            Assert.Equal(0, await target.Data.ScalarAsync<long>("select count(*) from user_settings where user_id = $1", CancellationToken.None, OldInstall.GuestId));
            // the installation: the proxies (a valid list) are carried by the rule, the rest is left out, the owner and the issuer stay what their steps wrote
            Assert.Equal("""["192.0.2.0/24","198.51.100.7"]""".Replace(",", ", "), await target.Data.ScalarAsync<string>("select value::text from instance_settings where key = 'proxy.trusted'", CancellationToken.None));
            Assert.Equal(0, await target.Data.ScalarAsync<long>("select count(*) from instance_settings where key in ('security.stepUp', 'backup.recovery', 'modules.switches', 'mcp.enabled', 'made.up.key')", CancellationToken.None));
            Assert.Equal(OldInstall.OwnerId.ToString(), await target.Data.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'oidc.owner'", CancellationToken.None));

            Assert.Contains(new ImportCount("instance_settings", 8, 1, 7), report.Counts);
            Assert.Contains(new ImportCount("user_settings", 11, 4, 7), report.Counts);
            Assert.Contains(report.Notes, n => n.Contains("UNKNOWN") && n.Contains("made.up.key"));
            Assert.Contains(report.Notes, n => n.Contains("UNKNOWN") && n.Contains("person.made.up"));
            Assert.Contains(report.Notes, n => n.Contains("NOT written") && n.Contains("lang -> lang"));
            Assert.Contains(report.Notes, n => n.Contains("security.stepUp") && n.Contains("left out"));
            Assert.Contains(report.Notes, n => n.Contains("backup.recovery"));
            Assert.Contains(report.Notes, n => n.Contains("2 uploaded picture(s)") && n.Contains("gap of the base"));
            Assert.Contains(report.Notes, n => n.Contains("1 row(s) belong to a person who was not carried"));
            Assert.DoesNotContain(report.Notes, n => n.Contains("192.0.2.0") || n.Contains("klingon") || n.Contains("#abcdef"));          // a value never stands in the report
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_failure_after_the_settings_leaves_nothing_and_a_copy_without_the_tables_still_imports()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        await old.AddSettingsAsync();
        await using var target = await Target.CreateAsync();
        var dir = ImportAccountsTests.Scratch();
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => target.Importer(step => { if (step == "settings") throw new InvalidOperationException("forced"); }).RunAsync(old.Connection, ImportAccountsTests.KeyFile(dir)));
            Assert.Equal(0, await target.CountAsync("users"));
            Assert.Equal(0, await target.CountAsync("user_settings"));
        }
        finally { Directory.Delete(dir, true); }

        await using var plain = await OldInstall.CreateAsync(AppKit.Database());
        await plain.DropSettingsAsync();
        await using var second = await Target.CreateAsync();
        var dir2 = ImportAccountsTests.Scratch();
        try
        {
            var report = await second.Importer().RunAsync(plain.Connection, ImportAccountsTests.KeyFile(dir2));
            Assert.DoesNotContain(report.Counts, c => c.Table == "user_settings");
            Assert.Equal(0, await second.CountAsync("user_settings"));
            Assert.DoesNotContain(report.Notes, n => n.Contains("wallpapers"));
        }
        finally { Directory.Delete(dir2, true); }
    }
}
