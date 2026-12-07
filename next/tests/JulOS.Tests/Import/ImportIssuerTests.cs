using Base.Accounts;
using Base.Data;
using JulOS.Hub;
using JulOS.Import;
using Npgsql;
using Target = JulOS.Tests.Import.ImportAccountsTests.Target;

namespace JulOS.Tests.Import;

/// <summary>Step 3b of docs/ON-BASE.md: what the import carries of the sign-in centre (apps, roles, signing keys, the address) and what it refuses, against a real PostgreSQL. Whether the carried things WORK is shown by <c>IssuerFlowTests</c>, which runs on an imported database.</summary>
public class ImportIssuerTests
{
    private static async Task Old(OldInstall old, string sql, params object[] args)
    {
        await using var conn = new NpgsqlConnection(old.Connection);
        await conn.OpenAsync();
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var a in args) cmd.Parameters.Add(new NpgsqlParameter { Value = a });
        await cmd.ExecuteNonQueryAsync();
    }

    [Fact]
    public async Task The_apps_keep_their_ids_secrets_and_addresses_the_roles_follow_the_people_and_the_address_of_the_centre_is_the_old_one()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        await using var target = await Target.CreateAsync();
        var dir = ImportAccountsTests.Scratch();
        try
        {
            var report = await target.Importer().RunAsync(old.Connection, ImportAccountsTests.KeyFile(dir));
            Assert.Contains(new ImportCount("oidc_apps", 2, 2, 0), report.Counts);
            Assert.Contains(new ImportCount("oidc_roles", 3, 2, 1), report.Counts);         // the leftover of an unconfirmed person is not carried
            Assert.Contains(new ImportCount("oidc_keys", 2, 2, 0), report.Counts);

            var apps = new IssuerApps(target.Data, TimeProvider.System);
            var app = (await apps.FindByClientIdAsync(OldInstall.AppClientId, CancellationToken.None))!;
            Assert.Equal(OldInstall.AppId, app.Id);
            Assert.True(app.Enabled);
            Assert.Equal([OldInstall.AppReturn], app.RedirectUris);
            Assert.Equal([OldInstall.AppLogoutReturn], app.PostLogoutUris);
            Assert.Equal(OldInstall.AppBackchannel, app.BackchannelUri);
            Assert.Equal(["user", "editor"], app.Roles);
            Assert.True(IssuerRules.SecretMatches(OldInstall.AppSecret, app.SecretHash));          // the app keeps its secret
            Assert.False((await apps.FindByClientIdAsync(OldInstall.BlockedClientId, CancellationToken.None))!.Enabled);
            Assert.Equal("editor", await apps.RoleOfAsync(app, OldInstall.MemberId, CancellationToken.None));
            Assert.Equal("admin", await apps.RoleOfAsync(app, OldInstall.OwnerId, CancellationToken.None));
            Assert.Null(await apps.RoleOfAsync(app, OldInstall.GuestId, CancellationToken.None));

            // the active key is the old one and its private part is now sealed with the NEW key (and not the old one); the retired one has none
            var box = target.Box;
            var sealedKey = (await target.Data.ScalarAsync<byte[]>("select private_sealed from oidc_keys where id = $1", CancellationToken.None, OldInstall.ActiveKeyId))!;
            Assert.Equal(OldInstall.ActiveKeyPkcs8, box.Decrypt(sealedKey, OldInstall.ActiveKeyId));
            Assert.Null(new SecretBox(OldInstall.OldKey).Decrypt(sealedKey, OldInstall.ActiveKeyId));
            Assert.Equal(OldInstall.ActiveKid, await target.Data.ScalarAsync<string>("select kid from oidc_keys where retired_at is null", CancellationToken.None));
            Assert.Null(await target.Data.ScalarAsync<byte[]>("select private_sealed from oidc_keys where id = $1", CancellationToken.None, OldInstall.RetiredKeyId));
            Assert.Equal(OldInstall.IssuerAddress, await new IssuerSettings(target.Data).GetAsync());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_private_key_that_does_not_open_or_does_not_belong_to_its_public_part_stops_the_import_before_anything_is_written()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        var dir = ImportAccountsTests.Scratch();
        try
        {
            // the public part of another key
            await using (var target = await Target.CreateAsync())
            {
                await Old(old, "update oidc_keys set public_key = $1 where id = $2", OldInstall.RetiredPublic, OldInstall.ActiveKeyId);
                var e = await Assert.ThrowsAsync<ImportException>(() => target.Importer().RunAsync(old.Connection, ImportAccountsTests.KeyFile(dir)));
                Assert.Contains("does not belong to its public part", e.Message);
                Assert.Equal(0, await target.TablesAsync());
            }
            // a sealed value that was changed (the seal notices)
            await using (var target = await Target.CreateAsync())
            {
                await Old(old, "update oidc_keys set public_key = $1, private_sealed = $3 where id = $2", OldInstall.ActivePublic, OldInstall.ActiveKeyId, OldInstall.SealBytes(Guid.NewGuid(), OldInstall.ActiveKeyPkcs8));   // sealed for another row id
                var e = await Assert.ThrowsAsync<ImportException>(() => target.Importer().RunAsync(old.Connection, ImportAccountsTests.KeyFile(dir)));
                Assert.Contains("cannot be opened with the old key", e.Message);
                Assert.Equal(0, await target.TablesAsync());
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_failure_after_the_sign_in_centre_was_written_leaves_nothing_of_it_in_the_new_database()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        await using var target = await Target.CreateAsync();
        var dir = ImportAccountsTests.Scratch();
        try
        {
            await Assert.ThrowsAsync<InvalidOperationException>(() => target.Importer(step => { if (step == "oidc") throw new InvalidOperationException("forced failure at the centre"); }).RunAsync(old.Connection, ImportAccountsTests.KeyFile(dir)));
            foreach (var table in new[] { "users", "oidc_apps", "oidc_roles", "oidc_keys", "instance_settings" }) Assert.Equal(0, await target.CountAsync(table));
            Assert.Equal(2, (await target.Importer().RunAsync(old.Connection, ImportAccountsTests.KeyFile(dir))).Counts.Single(c => c.Table == "oidc_apps").New);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task An_old_centre_without_an_address_or_with_one_that_is_not_valid_is_carried_without_it_and_the_centre_stays_off()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        var dir = ImportAccountsTests.Scratch();
        try
        {
            await Old(old, "delete from instance_settings where key = 'oidc.issuer'");
            await using (var target = await Target.CreateAsync())
            {
                await target.Importer().RunAsync(old.Connection, ImportAccountsTests.KeyFile(dir));
                Assert.Null(await new IssuerSettings(target.Data).GetAsync());
                Assert.Equal(2, await target.CountAsync("oidc_apps"));
            }
            await Old(old, "insert into instance_settings (key, value) values ('oidc.issuer', to_jsonb('http://julos.example.com'::text))");        // plain http: not an issuer
            await using (var target = await Target.CreateAsync())
            {
                await target.Importer().RunAsync(old.Connection, ImportAccountsTests.KeyFile(dir));
                Assert.Null(await new IssuerSettings(target.Data).GetAsync());
            }
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_backup_without_the_tables_of_the_sign_in_centre_is_refused_with_the_name_of_what_is_missing()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        await using var target = await Target.CreateAsync();
        var dir = ImportAccountsTests.Scratch();
        try
        {
            await Old(old, "drop table oidc_keys");
            var e = await Assert.ThrowsAsync<ImportException>(() => target.Importer().RunAsync(old.Connection, ImportAccountsTests.KeyFile(dir)));
            Assert.Contains("oidc_keys", e.Message);
            Assert.Equal(0, await target.TablesAsync());
        }
        finally { Directory.Delete(dir, true); }
    }
}
