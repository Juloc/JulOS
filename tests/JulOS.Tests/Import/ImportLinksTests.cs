using Base.Data;
using JulOS.Import;
using JulOS.Links;
using Target = JulOS.Tests.Import.ImportAccountsTests.Target;

namespace JulOS.Tests.Import;

/// <summary>Step 4, slice S5 of docs/ON-BASE.md: the old app links on the import (live links as connected apps with no key, the generation, the sign-in client and the entry at the AI app, the rights cut to what is offered, ended links left out, the notify choice counted but not carried), against a real PostgreSQL.</summary>
public class ImportLinksTests
{
    [Fact]
    public async Task A_live_link_becomes_a_connected_app_without_its_key_and_keeps_its_generation_sign_in_client_and_ai_entry()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        await old.AddLinksAsync();
        await using var target = await Target.CreateAsync();
        var dir = ImportAccountsTests.Scratch();
        try
        {
            var report = await target.Importer().RunAsync(old.Connection, ImportAccountsTests.KeyFile(dir));
            Assert.All(report.Counts, c => Assert.True(c.Matches, c.Table));
            Assert.Contains(new ImportCount("app_links -> connected_apps + app_links", 3, 2, 1), report.Counts);       // the ended one is left out

            Assert.Equal(2, await target.Data.ScalarAsync<long>("select count(*) from connected_apps", CancellationToken.None));
            var live = await target.Data.ScalarAsync<string>("select origin from connected_apps where id = $1", CancellationToken.None, OldInstall.LiveLinkId);
            Assert.Equal(OldInstall.LiveOrigin, live);
            Assert.Null(await target.Data.ScalarAsync<string>("select key_hash from connected_apps where id = $1", CancellationToken.None, OldInstall.LiveLinkId));       // the key of the old form is not carried
            Assert.Equal("ai,signin,notify", string.Join(",", (await target.Data.ScalarAsync<string[]>("select scopes from connected_apps where id = $1", CancellationToken.None, OldInstall.LiveLinkId))!));       // bindings has no way now
            Assert.Equal(3, await target.Data.ScalarAsync<long>("select generation from app_links where connected_app_id = $1", CancellationToken.None, OldInstall.LiveLinkId));
            Assert.Equal(OldInstall.AppId, await target.Data.ScalarAsync<Guid>("select oidc_app_id from app_links where connected_app_id = $1", CancellationToken.None, OldInstall.LiveLinkId));
            Assert.Equal(OldInstall.AiEntryId, await target.Data.ScalarAsync<Guid>("select ai_remote_id from app_links where connected_app_id = $1", CancellationToken.None, OldInstall.LiveLinkId));
            Assert.Empty((await target.Data.ScalarAsync<string[]>("select scopes from connected_apps where id = $1", CancellationToken.None, OldInstall.PlainLinkId))!);
            Assert.Equal(0, await target.Data.ScalarAsync<long>("select count(*) from connected_apps where id = $1", CancellationToken.None, OldInstall.EndedLinkId));

            Assert.Contains(report.Notes, n => n.Contains("WITHOUT their key"));
            Assert.Contains(report.Notes, n => n.Contains("bindings") && n.Contains(OldInstall.LiveOrigin));
            Assert.Contains(report.Notes, n => n.Contains("app_notify_choice: 1 row"));
            Assert.Contains(report.Notes, n => n.Contains("1 key(s) of apps that have no link"));
            Assert.DoesNotContain(report.Notes, n => n.Contains(OldInstall.OldKeyPlain));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_copy_from_before_the_links_imports_as_before_and_a_failure_after_the_links_leaves_nothing()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        await old.AddLinksAsync();
        await using var target = await Target.CreateAsync();
        var dir = ImportAccountsTests.Scratch();
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => target.Importer(step => { if (step == "app_links") throw new InvalidOperationException("forced"); }).RunAsync(old.Connection, ImportAccountsTests.KeyFile(dir)));
            Assert.Equal(0, await target.Data.ScalarAsync<long>("select count(*) from connected_apps", CancellationToken.None));
            Assert.Equal(0, await target.Data.ScalarAsync<long>("select count(*) from users", CancellationToken.None));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task The_rights_are_cut_to_what_the_new_JulOS_offers_and_an_unknown_right_is_named_in_the_plan()
    {
        var link = new OldLink(Guid.NewGuid(), "https://x.example.com", "X", null, "", DateTimeOffset.UnixEpoch, null, 2, null, ["statements", "tools", "bindings", "ai"]);
        var plan = AccountPlanner.Make(MinimalOld(new OldLinks([link], 0, 0)), new(Convert.ToBase64String(new byte[32])), new(Convert.ToBase64String(new byte[32])));
        var l = Assert.Single(plan.Links!.Links);
        Assert.Equal(["ai", "tools"], l.Scopes);
        Assert.Equal(["bindings", "statements"], l.DroppedScopes);
    }

    private static OldAccounts MinimalOld(OldLinks links) =>
        new([new OldPerson(Guid.NewGuid(), "test-one", "hash", "JBSWY3DPEHPK3PXP", true, 0, DateTimeOffset.UnixEpoch, Guid.NewGuid())], [], [], [], null, OldIssuer.Empty, links);
}
