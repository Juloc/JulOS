using Base.Accounts;
using Base.Data;
using JulOS.Import;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Extensions.DependencyInjection;
using Npgsql;

namespace JulOS.Tests.Import;

/// <summary>
/// Step 3a of docs/ON-BASE.md: the import of the accounts of a restored old JulOS, against a real PostgreSQL. A made-up old JulOS (<see cref="OldInstall"/>) is imported into an empty schema, and the result is
/// used the way the new JulOS uses it: the real sign-in of the base with the old password and a code made from the old secret, a recovery code, the base's passkey store, the base's history.
/// </summary>
public class ImportAccountsTests
{
    private static readonly string NewKey = Convert.ToBase64String(Enumerable.Repeat((byte)7, 32).ToArray());
    private const string Ip = "192.0.2.7";

    /// <summary>An empty new JulOS database: a schema of its own in the test database (nothing migrated yet; the import does that).</summary>
    internal sealed class Target : IAsyncDisposable
    {
        private readonly string _schema = "t_" + Guid.NewGuid().ToString("N");
        public string Connection { get; private set; } = "";
        public NpgsqlDataSource Data { get; private set; } = null!;
        public SecretBox Box { get; } = new(NewKey);

        public static async Task<Target> CreateAsync()
        {
            var t = new Target();
            var admin = AppKit.Database();
            await using (var source = NpgsqlDataSource.Create(admin)) await source.ExecAsync($"create schema {t._schema}", CancellationToken.None);
            t.Connection = new NpgsqlConnectionStringBuilder(admin) { SearchPath = t._schema, MaxPoolSize = 10, ConnectionIdleLifetime = 15 }.ConnectionString;
            t.Data = NpgsqlDataSource.Create(t.Connection);
            return t;
        }

        public ImportAccounts Importer(Action<string>? afterStep = null, Func<ImportReport, ImportReport>? changeReport = null) => new(Data, Connection, Box) { AfterStep = afterStep, ChangeReport = changeReport };

        public async Task<long> CountAsync(string table) => (await Data.ScalarAsync<long>($"select count(*) from {table}", CancellationToken.None))!;

        /// <summary>The number of tables in the schema: 0 means the import did not even migrate.</summary>
        public async Task<long> TablesAsync() => (await Data.ScalarAsync<long>("select count(*) from information_schema.tables where table_schema = $1", CancellationToken.None, _schema))!;

        public async ValueTask DisposeAsync()
        {
            await Data.DisposeAsync();
            await using var admin = NpgsqlDataSource.Create(AppKit.Database());
            await admin.ExecAsync($"drop schema {_schema} cascade", CancellationToken.None);
        }
    }

    internal static string KeyFile(string dir, string key = "")
    {
        var path = Path.Combine(dir, "old-secret.key");
        File.WriteAllText(path, (key.Length == 0 ? OldInstall.OldKey : key) + "\n");
        return path;
    }

    internal static string Scratch()
    {
        var dir = Path.Combine(Path.GetTempPath(), "julos-import-" + Guid.NewGuid().ToString("N"));
        Directory.CreateDirectory(dir);
        return dir;
    }

    [Fact]
    public async Task The_people_come_with_their_ids_subs_and_roles_and_every_count_adds_up()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        await using var target = await Target.CreateAsync();
        var dir = Scratch();
        try
        {
            var report = await target.Importer().RunAsync(old.Connection, KeyFile(dir));

            Assert.All(report.Counts, c => Assert.True(c.Matches, c.Table));
            Assert.Equal([new ImportCount("users", 4, 3, 1), new ImportCount("person_sub (users.oidc_sub)", 3, 3, 0), new ImportCount("recovery_codes", 3, 2, 1),
                new ImportCount("passkeys", 2, 1, 1), new ImportCount("security_audit -> account_audit", 5, 5, 0),
                new ImportCount("oidc_apps", 2, 2, 0), new ImportCount("oidc_roles", 3, 2, 1), new ImportCount("oidc_keys", 2, 2, 0),
                new ImportCount("instance_settings", 2, 0, 2)], report.Counts);

            var users = new UserStore(target.Data, target.Box);
            Assert.Equal(["admin"], (await users.FindByIdAsync(OldInstall.OwnerId))!.Roles);
            Assert.Equal(["member"], (await users.FindByIdAsync(OldInstall.MemberId))!.Roles);
            Assert.Equal(["member"], (await users.FindByIdAsync(OldInstall.GuestId))!.Roles);
            Assert.Null(await users.FindByIdAsync(OldInstall.PendingId));          // an unconfirmed leftover is no person
            Assert.Equal(OldInstall.OwnerSub, await target.Data.ScalarAsync<Guid>("select sub from person_sub where user_id = $1", CancellationToken.None, OldInstall.OwnerId));
            Assert.Equal(OldInstall.MemberSub, await target.Data.ScalarAsync<Guid>("select sub from person_sub where user_id = $1", CancellationToken.None, OldInstall.MemberId));
            Assert.Equal(OldInstall.GuestSub, await target.Data.ScalarAsync<Guid>("select sub from person_sub where user_id = $1", CancellationToken.None, OldInstall.GuestId));
            Assert.Equal(5, (await users.FindByIdAsync(OldInstall.OwnerId))!.TotpLastStep);
            Assert.Equal(OldInstall.OwnerSecret, (await users.FindByIdAsync(OldInstall.OwnerId))!.TotpSecret);        // opened with the old key, sealed with the new one
            Assert.Equal(OldInstall.GuestSecret, (await users.FindByIdAsync(OldInstall.GuestId))!.TotpSecret);        // a plain one of an old start without a key is sealed too
            Assert.DoesNotContain(OldInstall.OwnerSecret, await target.Data.ScalarAsync<string>("select totp_secret from users where id = $1", CancellationToken.None, OldInstall.OwnerId));

            Assert.Contains(report.Notes, n => n.Contains("owner: the pinned owner") && n.Contains("1 admin, 2 member"));
            Assert.Contains(report.Notes, n => n.Contains("1 account(s) with an unconfirmed authenticator were left out"));
            Assert.Contains(report.Notes, n => n.Contains("2 history line(s) belong to nobody"));
            Assert.Contains("oidc.owner.set x1", report.HistoryEvents);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_person_signs_in_with_the_old_password_and_a_code_from_the_old_secret_and_a_recovery_code_works_once()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        await using var target = await Target.CreateAsync();
        var dir = Scratch();
        try
        {
            await target.Importer().RunAsync(old.Connection, KeyFile(dir));

            // the app itself, on the imported database and the new key: the real sign-in of the base
            await using var app = JulOSHost.Build([], b =>
            {
                b.Configuration["BASE_DB"] = target.Connection;
                b.Configuration["BASE_SECRET_KEY"] = NewKey;
                b.Configuration["BASE_SETUP_CODE"] = "TEST-CODE-0000";
                b.WebHost.UseTestServer();
            });
            await JulOSHost.StartAsync(app);
            var accounts = app.Services.GetRequiredService<AccountService>();
            Assert.False(await accounts.SetupNeededAsync());          // the setup is closed: the people are there

            string Code(string secret) => Totp.Hotp(Base32.Decode(secret), DateTimeOffset.UtcNow.ToUnixTimeSeconds() / Totp.StepSeconds);

            var owner = await accounts.LoginAsync("test-owner", OldInstall.OwnerPassword, Code(OldInstall.OwnerSecret), Ip, "test");
            Assert.True(owner.Ok, owner.Error?.Code);
            Assert.Equal(["admin"], owner.Value.Roles);
            var guest = await accounts.LoginAsync("test-guest", OldInstall.GuestPassword, Code(OldInstall.GuestSecret), Ip, "test");
            Assert.True(guest.Ok, guest.Error?.Code);

            Assert.False((await accounts.LoginAsync("test-member", "wrong-throwaway", Code(OldInstall.MemberSecret), Ip, "test")).Ok);
            var byRecovery = await accounts.LoginAsync("test-member", OldInstall.MemberPassword, OldInstall.MemberRecoveryCode, Ip, "test");
            Assert.True(byRecovery.Ok, byRecovery.Error?.Code);
            Assert.Equal(1, byRecovery.Value.RecoveryLeft);
            Assert.False((await accounts.LoginAsync("test-member", OldInstall.MemberPassword, OldInstall.MemberRecoveryCode, Ip, "test")).Ok);        // used up
            Assert.False((await accounts.LoginAsync("test-pending", "pending-throwaway-4", Code("GEZDGNBVGY3TQOJQ"), Ip, "test")).Ok);        // not carried

            // the history: the lines of the old one by person, and the new sign-in beside them
            var history = await app.Services.GetRequiredService<AuditStore>().ListForUserAsync(OldInstall.OwnerId, 50);
            Assert.Contains(history, e => e.Event == "oidc.owner.set");
            Assert.Contains(history, e => e.Event == "login.ok");
            var memberLines = await app.Services.GetRequiredService<AuditStore>().ListForUserAsync(OldInstall.MemberId, 50);
            Assert.Contains(memberLines, e => e.Event == "backup_key.set");
            Assert.DoesNotContain(memberLines, e => e.Event == "hosts.set");          // a line from before the person existed is a deleted namesake's
            Assert.Equal(2, await target.Data.ScalarAsync<long>("select count(*) from account_audit where user_id is null and event in ('hosts.set', 'proxies.set')", CancellationToken.None));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_passkey_is_in_the_bases_table_for_the_same_person_and_the_user_handle_is_the_old_one()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        await using var target = await Target.CreateAsync();
        var dir = Scratch();
        try
        {
            await target.Importer().RunAsync(old.Connection, KeyFile(dir));

            var keys = new PasskeyStore(target.Data);
            var key = await keys.FindByCredentialAsync(OldInstall.MemberCredential);
            Assert.NotNull(key);
            Assert.Equal(OldInstall.MemberId, key.UserId);
            Assert.Equal(7, key.SignCount);
            Assert.Equal([1, 2, 3, 4, 5], key.PublicKey);
            Assert.Single(await keys.CredentialIdsAsync(OldInstall.MemberId));
            Assert.Empty(await keys.CredentialIdsAsync(OldInstall.PendingId));
            Assert.Equal("Test phone", await target.Data.ScalarAsync<string>("select name from passkeys where user_id = $1", CancellationToken.None, OldInstall.MemberId));
            Assert.True(await target.Data.ScalarAsync<bool>("select backup_eligible and backed_up from passkeys where user_id = $1", CancellationToken.None, OldInstall.MemberId));
            // the old JulOS used the bytes of the id as the user handle (PasskeyRules.UserHandle); the base does the same, so a carried passkey is still the person's own
            Assert.Equal(OldInstall.MemberId.ToByteArray(), PasskeyRules.UserHandle(OldInstall.MemberId));
            Assert.True(PasskeyRules.HandleMatches(OldInstall.MemberId.ToByteArray(), OldInstall.MemberId));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_wrong_old_key_stops_the_import_before_anything_is_written_not_even_the_migrations()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        await using var target = await Target.CreateAsync();
        var dir = Scratch();
        try
        {
            var wrong = Convert.ToBase64String(Enumerable.Repeat((byte)9, 32).ToArray());
            var e = await Assert.ThrowsAsync<ImportException>(() => target.Importer().RunAsync(old.Connection, KeyFile(dir, wrong)));
            Assert.Contains("cannot be opened with the old key", e.Message);
            Assert.DoesNotContain(OldInstall.OwnerSecret, e.Message);
            Assert.Equal(0, await target.TablesAsync());
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_failure_in_the_middle_of_the_write_leaves_the_new_database_empty()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        await using var target = await Target.CreateAsync();
        var dir = Scratch();
        try
        {
            var boom = await Assert.ThrowsAsync<InvalidOperationException>(() => target.Importer(step => { if (step == "passkeys") throw new InvalidOperationException("forced failure after the passkeys"); }).RunAsync(old.Connection, KeyFile(dir)));
            Assert.Contains("forced", boom.Message);
            foreach (var table in new[] { "users", "person_sub", "recovery_codes", "passkeys", "account_audit" }) Assert.Equal(0, await target.CountAsync(table));

            // and the same import without the failure then works: nothing of the first try is in the way
            var report = await target.Importer().RunAsync(old.Connection, KeyFile(dir));
            Assert.Equal(3, report.Counts[0].New);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_count_that_does_not_add_up_takes_the_whole_write_back_so_nothing_was_written_is_true()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        await using var target = await Target.CreateAsync();
        var dir = Scratch();
        try
        {
            // the check is inside the transaction: the people, the codes and the history are all written when it throws, and all gone after
            var bad = await Assert.ThrowsAsync<ImportException>(() => target.Importer(changeReport: r => r with { Counts = [.. r.Counts, new ImportCount("users", 5, 1, 1)] }).RunAsync(old.Connection, KeyFile(dir)));
            Assert.Contains("do not add up", bad.Message);
            foreach (var table in new[] { "users", "person_sub", "recovery_codes", "passkeys", "account_audit" }) Assert.Equal(0, await target.CountAsync(table));

            // the same import with an honest report then works: nothing of the first try is in the way
            Assert.Equal(3, (await target.Importer().RunAsync(old.Connection, KeyFile(dir))).Counts[0].New);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_second_import_into_a_database_that_has_people_is_refused_and_changes_nothing()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        await using var target = await Target.CreateAsync();
        var dir = Scratch();
        try
        {
            await target.Importer().RunAsync(old.Connection, KeyFile(dir));
            var e = await Assert.ThrowsAsync<ImportException>(() => target.Importer().RunAsync(old.Connection, KeyFile(dir)));
            Assert.Contains("already has 3 account(s)", e.Message);
            Assert.Equal(3, await target.CountAsync("users"));
            Assert.Equal(5, await target.CountAsync("account_audit"));
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task A_staging_database_that_is_in_use_or_is_the_target_itself_is_refused()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        await using var target = await Target.CreateAsync();
        var dir = Scratch();
        try
        {
            // a live JulOS keeps connections open: one is enough to refuse
            await using (var other = new NpgsqlConnection(old.Connection))
            {
                await other.OpenAsync();
                var e = await Assert.ThrowsAsync<ImportException>(() => target.Importer().RunAsync(old.Connection, KeyFile(dir)));
                Assert.Contains("in use", e.Message);
            }
            Assert.Equal(0, await target.TablesAsync());

            var same = await Assert.ThrowsAsync<ImportException>(() => target.Importer().RunAsync(target.Connection, KeyFile(dir)));
            Assert.Contains("the same one", same.Message);

            // not a backup of the old JulOS at all
            var notOld = await Assert.ThrowsAsync<ImportException>(() => target.Importer().RunAsync(new NpgsqlConnectionStringBuilder(AppKit.Database()) { Database = "template1", Pooling = false }.ConnectionString, KeyFile(dir)));
            Assert.Contains("no table", notOld.Message);
        }
        finally { Directory.Delete(dir, true); }
    }

    [Fact]
    public async Task Nothing_is_written_to_the_staging_database()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        await using var target = await Target.CreateAsync();
        var dir = Scratch();
        try
        {
            async Task<string> Fingerprint()
            {
                await using var conn = new NpgsqlConnection(old.Connection);
                await conn.OpenAsync();
                await using var cmd = new NpgsqlCommand("select (select count(*) from users) || '/' || (select count(*) from recovery_codes) || '/' || (select count(*) from passkeys) || '/' || (select count(*) from security_audit) || '/' || (select count(*) from schema_migrations) || '/' || (select string_agg(totp_secret, ',' order by id) from users)", conn);
                return (string)(await cmd.ExecuteScalarAsync())!;
            }
            var before = await Fingerprint();
            await target.Importer().RunAsync(old.Connection, KeyFile(dir));
            Assert.Equal(before, await Fingerprint());
        }
        finally { Directory.Delete(dir, true); }
    }

    // ---- the pure rules ----

    private static OldPerson Person(string name, string created, bool confirmed = true, Guid? id = null) =>
        new(id ?? Guid.NewGuid(), name, "hash-" + name, "plain-secret-" + name, confirmed, 0, DateTimeOffset.Parse(created), Guid.NewGuid());

    private static OldAccounts Accounts(Guid? pinned, params OldPerson[] people) => new(people, [], [], [], pinned, OldIssuer.Empty);

    [Fact]
    public void The_owner_is_the_pinned_person_else_the_oldest_confirmed_one_and_everybody_else_a_member()
    {
        var a = Person("a", "2024-03-01T00:00:00Z"); var b = Person("b", "2024-01-01T00:00:00Z"); var c = Person("c", "2023-01-01T00:00:00Z", confirmed: false);
        var oldBox = new SecretBox(OldInstall.OldKey); var newBox = new SecretBox(NewKey);

        var pinned = AccountPlanner.Make(Accounts(a.Id, a, b, c), oldBox, newBox);
        Assert.Equal([ImportRoles.Owner, ImportRoles.Other], pinned.People.Select(p => p.Role));
        Assert.Equal([a.Id, b.Id], pinned.People.Select(p => p.Id));
        Assert.Equal([a.OidcSub, b.OidcSub], pinned.People.Select(p => p.Sub));
        Assert.Equal([c], pinned.SkippedPeople);

        var never = AccountPlanner.Make(Accounts(null, a, b, c), oldBox, newBox);          // the unconfirmed c is older, but is no person: b is the oldest confirmed
        Assert.Equal(ImportRoles.Owner, never.People.Single(p => p.Id == b.Id).Role);
        Assert.Equal(ImportRoles.Other, never.People.Single(p => p.Id == a.Id).Role);
    }

    [Fact]
    public void A_pinned_owner_who_is_not_a_confirmed_account_or_nobody_to_carry_stops_the_plan()
    {
        var a = Person("a", "2024-03-01T00:00:00Z"); var c = Person("c", "2023-01-01T00:00:00Z", confirmed: false);
        var oldBox = new SecretBox(OldInstall.OldKey); var newBox = new SecretBox(NewKey);
        Assert.Contains("needs an administrator", Assert.Throws<ImportException>(() => AccountPlanner.Make(Accounts(c.Id, a, c), oldBox, newBox)).Message);
        Assert.Contains("needs an administrator", Assert.Throws<ImportException>(() => AccountPlanner.Make(Accounts(Guid.NewGuid(), a), oldBox, newBox)).Message);
        Assert.Contains("not a name the sign-in accepts", Assert.Throws<ImportException>(() => AccountPlanner.Make(Accounts(null, a, Person("Bad Name", "2024-01-01T00:00:00Z")), oldBox, newBox)).Message);
        Assert.Contains("nobody to carry", Assert.Throws<ImportException>(() => AccountPlanner.Make(Accounts(null, c), oldBox, newBox)).Message);
    }

    [Fact]
    public void Rows_of_an_account_that_is_left_out_stay_behind_and_are_counted()
    {
        var a = Person("a", "2024-03-01T00:00:00Z"); var c = Person("c", "2023-01-01T00:00:00Z", confirmed: false);
        var old = new OldAccounts([a, c], [new OldRecoveryCode(a.Id, "h1"), new OldRecoveryCode(c.Id, "h2")],
            [new OldPasskey(Guid.NewGuid(), c.Id, new byte[16], [1], 0, "k", null, false, false, DateTimeOffset.UnixEpoch, null)], [], a.Id, OldIssuer.Empty);
        var plan = AccountPlanner.Make(old, new SecretBox(OldInstall.OldKey), new SecretBox(NewKey));
        Assert.Single(plan.RecoveryCodes);
        Assert.Equal(1, plan.SkippedRecoveryCodes);
        Assert.Empty(plan.Passkeys);
        Assert.Equal(1, plan.SkippedPasskeys);
    }

    // ---- the command ----

    [Fact]
    public async Task The_command_reads_its_settings_prints_the_table_and_ends_with_ok_or_says_why_nothing_was_written()
    {
        await using var old = await OldInstall.CreateAsync(AppKit.Database());
        await using var target = await Target.CreateAsync();
        var dir = Scratch();
        try
        {
            var stagingFile = Path.Combine(dir, "staging.txt");
            File.WriteAllText(stagingFile, old.Connection);
            var data = Path.Combine(dir, "data");
            Directory.CreateDirectory(data);
            File.WriteAllText(Path.Combine(data, "secret.key"), NewKey + "\n");
            string? Env(string name) => name switch { "BASE_DB" => target.Connection, "BASE_DATA" => data, _ => null };

            var output = new StringWriter(); var error = new StringWriter();
            Assert.Equal(2, await ImportCommand.RunAsync(["--old-key", KeyFile(dir)], Env, output, error));          // no staging given
            Assert.Equal(2, await ImportCommand.RunAsync(["--staging-file", stagingFile, "--staging", old.Connection, "--old-key", KeyFile(dir)], Env, output, error));          // two ways at once

            var wrong = new StringWriter();
            Assert.Equal(1, await ImportCommand.RunAsync(["--staging-file", stagingFile, "--old-key", KeyFile(dir, Convert.ToBase64String(new byte[32]))], Env, output, wrong));
            Assert.Contains("nothing was written", wrong.ToString());
            Assert.Equal(0, await target.TablesAsync());

            Assert.Equal(0, await ImportCommand.RunAsync(["--staging-file", stagingFile, "--old-key", KeyFile(dir)], Env, output, error));
            var text = output.ToString();
            Assert.Contains("| users | 4 | 3 | 1 |", text);
            Assert.Contains("import: ok", text);
            Assert.DoesNotContain(old.Connection, text);          // no connection string, no secret in what it prints
            Assert.DoesNotContain(OldInstall.OwnerSecret, text);
            Assert.Equal(3, await target.CountAsync("users"));
        }
        finally { Directory.Delete(dir, true); }
    }
}
