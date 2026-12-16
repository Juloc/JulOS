using System.Net;
using System.Text.Json;
using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using Base.Service;
using Base.Web;
using JulOS.Hub;
using JulOS.SignInCopy;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.IdentityModel.JsonWebTokens;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace JulOS.Tests.SignIn;

/// <summary>
/// The copy command <c>signin-copy</c> (docs/SIGNIN-SERVICE.md, step 2, decision 131) on two throwaway databases: a made-up JulOS install (people with a real password, a passkey record, sessions, a remembered device, an app, a standard client, the signing keys,
/// settings, and rows that belong to JulOS alone) is copied into a sign-in service that was started once. Counts and hashes agree on both sides; a person signs in at the service with the copied password; a target with people is refused without
/// <c>--replace</c>; the way back round-trips and loses nothing of JulOS's own; a key that does not fit takes everything back. Nobody here is real, every secret is throwaway (SEC-06, C-07).
/// </summary>
public class SignInCopyTests
{
    private const string Password = "Throwaway-passw0rd-for-tests-1", Issuer = "https://os.example.com", Slug = "notes-app", Origin = "https://notes.example.com", Callback = Origin + "/signin-oidc";
    private const string Verifier = "verifier-throwaway-0123456789-abcdefghijklmnopqrstuvwxyz-ABCDEFG";

    /// <summary>JulOS with a made-up install, and an empty sign-in service (started once: its tables exist).</summary>
    private sealed class Install : IAsyncDisposable
    {
        public required AppKit Julos, Service;
        public required Guid Owner, Member;
        public required string StandardSecret;
        public byte[] CredentialId = [];

        public static async Task<Install> CreateAsync()
        {
            var julos = await AppKit.StartAsync(background: false);
            var service = await AppKit.StartAsync(background: false, signIn: true);
            var users = julos.App.Services.GetRequiredService<UserStore>();
            var hasher = julos.App.Services.GetRequiredService<PasswordHasher>();
            var owner = await users.CreateAsync("the-owner", await hasher.HashAsync(Password), "JBSWY3DPEHPK3PXP", confirmed: true, [IssuerRules.Hash("recovery-one"), IssuerRules.Hash("recovery-two")], ["admin"], replacePending: false);
            await julos.Data.ExecAsync("update users set no_totp = true where id = $1", CancellationToken.None, owner.Id);          // a person whose password is all there is: the right password signs in (the second factor is optional)
            await julos.Data.ExecAsync("insert into person_sub (user_id) values ($1)", CancellationToken.None, owner.Id);
            var member = await users.CreateAsync("plain-member", await hasher.HashAsync(Password + "-m"), "JBSWY3DPEHPK3PXP", confirmed: true, [], ["member"], replacePending: false);
            var invited = await users.CreateInvitedAsync("waiting-person", "member");
            await julos.App.Services.GetRequiredService<InviteStore>().CreateAsync(invited.Id, "the-owner");
            await julos.App.Services.GetRequiredService<SessionStore>().CreateAsync(owner.Id, AppKit.Ip, "test agent");
            await julos.App.Services.GetRequiredService<RememberedDeviceStore>().IssueAsync(owner.Id, "Firefox on Linux", DateTimeOffset.UtcNow);

            // the settings the service reads, and one that is JulOS's alone
            foreach (var (key, value) in new[] { ("oidc.issuer", Issuer), ("oidc.owner", owner.Id.ToString()), ("site.address", Issuer), ("tools.ai_origin", "https://ai.example.com") })
                await julos.Data.ExecAsync("insert into instance_settings (key, value) values ($1, to_jsonb($2::text)) on conflict (key) do update set value = excluded.value", CancellationToken.None, key, value);
            await julos.Data.ExecAsync("insert into user_settings (user_id, key, value) values ($1, 'lang', to_jsonb('en'::text)), ($1, 'ai.tools', to_jsonb('off'::text))", CancellationToken.None, owner.Id);

            // an app of the base kind and a standard client with a declared role, both with a person who holds a role
            var appId = Guid.NewGuid();
            await julos.Data.ExecAsync(
                "insert into oidc_apps (id, name, client_id, secret_hash, redirect_uris, post_logout_uris, backchannel_uri, roles, enabled, created_at, secret_changed_at, backchannel_private) values ($1, 'Satellite', $2, $3, $4, '{}', $5, $6, true, now(), now(), false)",
                CancellationToken.None, appId, "abcdefabcdefabcdefabcdefabcdefab", IssuerRules.Hash("satellite-secret-throwaway"), new[] { "https://rp.example.com" + HubPaths.Callback }, "https://rp.example.com" + HubPaths.BackChannelLogout, new[] { "admin", "member" });
            await julos.Data.ExecAsync("insert into oidc_roles (app_id, user_id, role) values ($1, $2, 'member')", CancellationToken.None, appId, member.Id);
            string secret;
            await using (var tx = await SqlTx.BeginAsync(julos.Data, CancellationToken.None))
            {
                var made = await StandardClients.UpsertAsync(tx, Slug, Origin, new StandardPaths("/signin-oidc", "/signed-out"), name: "Notes", roles: ["owner", "member"]);
                Assert.True(made.Ok, made.Error?.Code);
                secret = made.Value.Secret!;
                Assert.True(await AppRegistry.SetRoleAsync(tx, made.Value.Id, owner.Id, "member", CancellationToken.None));
                await AppDeclaration.SetAsync(tx, made.Value.Id, ["owner", "member"], [new AppPermission("notes.read", ["owner", "member"])], DateTimeOffset.UtcNow, CancellationToken.None);
                await tx.CommitAsync(CancellationToken.None);
            }
            await julos.Data.ExecAsync("insert into oidc_logouts (app_id, sub, user_name, sid, reason) values ($1, $2, 'the-owner', 'sid-1', 'sign_out')", CancellationToken.None, appId, owner.Id);

            // a passkey record, as a browser's registration leaves it (the keys are made up; the check of a passkey is the base's)
            var credential = System.Security.Cryptography.RandomNumberGenerator.GetBytes(32);
            await julos.Data.ExecAsync("insert into passkeys (user_id, credential_id, public_key, sign_count, name, backup_eligible, backed_up) values ($1, $2, $3, 5, 'Laptop key', true, true)", CancellationToken.None,
                owner.Id, credential, System.Security.Cryptography.RandomNumberGenerator.GetBytes(77));
            await julos.Data.ExecAsync("insert into sign_in_steps (hash, user_id, ip, tries, expires_at) values ($1, $2, '192.0.2.9', 1, now() + interval '5 minutes')", CancellationToken.None, System.Security.Cryptography.RandomNumberGenerator.GetBytes(32), member.Id);
            await julos.Client.GetStringAsync("/oidc/jwks");          // the signing keys exist now (ES256 for the base app, RS256 for the standard client)

            // what belongs to JulOS alone: a machine of the owner (it hangs on the person by cascade)
            await julos.Data.ExecAsync("insert into hosts (user_id, name) values ($1, 'made-up machine')", CancellationToken.None, owner.Id);
            return new Install { Julos = julos, Service = service, Owner = owner.Id, Member = member.Id, StandardSecret = secret, CredentialId = credential };
        }

        public async ValueTask DisposeAsync()
        {
            await Service.DisposeAsync();
            await Julos.DisposeAsync();
        }

        public Func<string, string?> Env(string? key = null) => name => name switch { "BASE_DB" => Julos.Connection, "BASE_SECRET_KEY" => key ?? AppKit.Key, _ => null };
    }

    private sealed record Ran(int Exit, string Output, string Error);

    private static async Task<Ran> CopyAsync(Func<string, string?> env, params string[] args)
    {
        var output = new StringWriter();
        var error = new StringWriter();
        var exit = await SignInCopyCommand.RunAsync(args, env, output, error);
        return new Ran(exit, output.ToString(), error.ToString());
    }

    private static Task<long> CountAsync(AppKit kit, string sql, params object[] args) => kit.Data.ScalarAsync<long>(sql, CancellationToken.None, args);

    /// <summary>The lines the command printed per table: name, rows and hash on each side.</summary>
    private static List<(string Table, long SourceRows, string SourceHash, long TargetRows, string TargetHash, bool Same)> Lines(string output) =>
        [.. Regex.Matches(output, @"^(\w+)\s+source\s+(\d+) rows sha256 ([0-9a-f]{64})\s+target\s+(\d+) rows sha256 ([0-9a-f]{64})\s+(same|DIFFERENT)$", RegexOptions.Multiline)
            .Select(m => (m.Groups[1].Value, long.Parse(m.Groups[2].Value), m.Groups[3].Value, long.Parse(m.Groups[4].Value), m.Groups[5].Value, m.Groups[6].Value == "same"))];

    /// <summary>The service as a person meets it after the copy: the program started again over the copied database (it is the restart of the cutover).</summary>
    private static async Task<AppKit> RestartAsync(AppKit service)
    {
        await service.App.StopAsync();
        return await AppKit.StartAsync(background: false, signIn: true, over: service);
    }

    // ---- the copy ----

    [Fact]
    public async Task A_made_up_install_is_copied_and_every_table_has_the_same_count_and_hash_on_both_sides()
    {
        await using var i = await Install.CreateAsync();
        var run = await CopyAsync(i.Env(), "--to", i.Service.Connection);
        Assert.True(run.Exit == 0, run.Output + run.Error);
        Assert.Contains("signin-copy: ok", run.Output);

        var lines = Lines(run.Output);
        Assert.Equal(CopyPlan.Tables.Select(t => t.Name), lines.Select(l => l.Table));
        Assert.All(lines, l => { Assert.True(l.Same, l.Table); Assert.Equal(l.SourceRows, l.TargetRows); Assert.Equal(l.SourceHash, l.TargetHash); });
        // the made-up install is really in it (a copy of nothing would agree too)
        foreach (var (table, atLeast) in new[] { ("users", 3), ("recovery_codes", 2), ("passkeys", 1), ("invites", 1), ("person_sub", 1), ("oidc_apps", 2), ("oidc_roles", 2),
            ("oidc_logouts", 1), ("oidc_keys", 2), ("oidc_app_permissions", 1), ("account_audit", 0) })
            Assert.True(lines.Single(l => l.Table == table).TargetRows >= atLeast, $"{table} holds {lines.Single(l => l.Table == table).TargetRows} rows");

        // an independent look: the same rows by the people's own columns, and the sealed bytes untouched
        foreach (var sql in new[]
        {
            "select coalesce(md5(string_agg(id::text || name || password_hash || totp_secret || array_to_string(roles, ',') || state, '|' order by id)), '') from users",
            "select coalesce(md5(string_agg(encode(credential_id, 'hex') || encode(public_key, 'hex') || sign_count::text || name, '|' order by id)), '') from passkeys",
            "select coalesce(md5(string_agg(id::text || kid || coalesce(encode(private_sealed, 'hex'), ''), '|' order by id)), '') from oidc_keys",
        })
            Assert.Equal(await i.Julos.Data.ScalarAsync<string>(sql, CancellationToken.None), await i.Service.Data.ScalarAsync<string>(sql, CancellationToken.None));

        // the settings the service reads came, the one of JulOS did not; JulOS's own tables are not in the service
        Assert.Equal(["oidc.issuer", "oidc.owner", "site.address"], (await i.Service.Data.QueryAsync("select key from instance_settings where key not in ('people.registration') order by key", r => r.GetString(0), CancellationToken.None)));
        Assert.Equal(1, await CountAsync(i.Service, "select count(*) from user_settings where key = 'lang'"));
        Assert.Equal(0, await CountAsync(i.Service, "select count(*) from user_settings where key = 'ai.tools'"));
        Assert.Equal(0, await CountAsync(i.Service, "select count(*) from information_schema.tables where table_schema = current_schema() and table_name in ('hosts', 'tool_clients', 'app_links')"));
        // what is dead in the service (its own cookie names) is not carried over: JulOS holds a session, a remembered device and a step, the service none of them
        foreach (var left in CopyPlan.Left)
        {
            Assert.True(await CountAsync(i.Julos, $"select count(*) from {left}") >= 1, left);
            Assert.Equal(0, await CountAsync(i.Service, $"select count(*) from {left}"));
            Assert.DoesNotContain(left, lines.Select(l => l.Table));
        }
        // and the source is as it was: a read only transaction wrote nothing
        Assert.Equal(1, await CountAsync(i.Julos, "select count(*) from hosts"));
    }

    [Fact]
    public async Task The_plan_holds_every_table_of_the_six_scripts_of_the_set_signin_and_nothing_the_service_lacks()
    {
        var named = JulOS.SignIn.SignInHost.Migrations.Scripts
            .SelectMany(s => Regex.Matches(s.Sql, @"create table (\w+)", RegexOptions.IgnoreCase).Select(m => m.Groups[1].Value)).ToList();
        Assert.True(named.Count >= 12);
        Assert.All(named, t => Assert.True(CopyPlan.Tables.Any(p => p.Name == t) || CopyPlan.Left.Contains(t), t));
        Assert.Equal(CopyPlan.Tables.Count, CopyPlan.Tables.Select(t => t.Name).Distinct().Count());
        await using var service = await AppKit.StartAsync(background: false, signIn: true);
        var tables = await service.Data.QueryAsync("select table_name from information_schema.tables where table_schema = current_schema()", r => r.GetString(0), CancellationToken.None);
        Assert.All(CopyPlan.Tables, t => Assert.Contains(t.Name, tables));
        Assert.All(CopyPlan.Left, t => Assert.DoesNotContain(CopyPlan.Tables, p => p.Name == t));
        // the settings go forward only: the way back has every table but them
        Assert.Equal(["instance_settings"], CopyPlan.Tables.Where(t => t.ForwardOnly).Select(t => t.Name));
        Assert.Equal(CopyPlan.Tables.Count - 1, CopyPlan.Back.Count);
        Assert.DoesNotContain(CopyPlan.Back, t => t.Name == "instance_settings");
    }

    [Fact]
    public async Task A_person_signs_in_at_the_service_with_the_copied_password_and_the_signing_key_is_the_copied_one()
    {
        await using var i = await Install.CreateAsync();
        var kidAtJulos = await i.Julos.Data.QueryAsync("select kid from oidc_keys order by kid", r => r.GetString(0), CancellationToken.None);
        Assert.True((await CopyAsync(i.Env(), "--to", i.Service.Connection)).Exit == 0);
        await using var service = await RestartAsync(i.Service);          // the service starts on the copied database
        Assert.Equal(kidAtJulos, await service.Data.QueryAsync("select kid from oidc_keys order by kid", r => r.GetString(0), CancellationToken.None));

        // the copied passkey record is there, and the relying party is the address of JulOS: os.<domain>, as for every passkey so far
        Assert.Equal(1, await CountAsync(service, "select count(*) from passkeys where credential_id = $1 and name = 'Laptop key' and sign_count = 5", i.CredentialId));
        var site = service.App.Services.GetRequiredService<PasskeySite>();
        Assert.NotNull(site.Where);
        Assert.Equal("os.example.com", site.Where!.RpId);
        Assert.Equal(Issuer, site.Where.Origin);

        // the password of the made-up install signs in at the service, through the base's sign-in (the code the sign-in page runs), and a wrong one does not
        var accounts = service.App.Services.GetRequiredService<AccountService>();
        var signedIn = await accounts.LoginAsync("the-owner", Password, null, AppKit.Ip, "test agent");
        Assert.True(signedIn.Ok, signedIn.Error?.Code);
        Assert.Equal(["admin"], signedIn.Value.Roles);
        var wrong = await accounts.LoginAsync("the-owner", Password + "x", null, AppKit.Ip, "test agent");
        Assert.False(wrong.Ok);

        // the session is the service's and only under the service's cookie: the page of the account opens with it
        using var account = new HttpRequestMessage(HttpMethod.Get, "/account");
        account.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOS.SignIn.SignInHost.AppIdValue), https: false) + "=" + signedIn.Value.Token);
        using var opened = await service.Client.SendAsync(account);
        Assert.Equal(HttpStatusCode.OK, opened.StatusCode);
        using var underJulosName = new HttpRequestMessage(HttpMethod.Get, "/account");
        underJulosName.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOSHost.AppIdValue), https: false) + "=" + signedIn.Value.Token);
        using var refused = await service.Client.SendAsync(underJulosName);
        Assert.NotEqual(HttpStatusCode.OK, refused.StatusCode);

        // and with that session the copied standard client signs in through the issuer of the service: the id token checks against the key set of the service
        var url = $"/oidc/authorize?client_id={Slug}&redirect_uri={Uri.EscapeDataString(Callback)}&response_type=code&scope={Uri.EscapeDataString("openid profile roles offline_access")}&state=s1&nonce=n1&code_challenge={IssuerRules.S256(Verifier)}&code_challenge_method=S256";
        using var visit = new HttpRequestMessage(HttpMethod.Get, url);
        visit.Headers.Add("Cookie", Cookies.SessionName(new AppId(JulOS.SignIn.SignInHost.AppIdValue), https: false) + "=" + signedIn.Value.Token);
        visit.Headers.Add("Sec-Fetch-Site", "cross-site");
        using var answer = await service.Client.SendAsync(visit);
        var to = WebUtility.HtmlDecode(Regex.Match(await answer.Content.ReadAsStringAsync(), "http-equiv=\"refresh\" content=\"0;url=([^\"]*)\"").Groups[1].Value);
        Assert.StartsWith(Callback + "?", to);
        var code = Microsoft.AspNetCore.WebUtilities.QueryHelpers.ParseQuery(new Uri(to).Query)["code"].ToString();
        using var exchange = await service.Client.PostAsync("/oidc/token", new FormUrlEncodedContent(new Dictionary<string, string>
        {
            ["grant_type"] = "authorization_code", ["code"] = code, ["redirect_uri"] = Callback, ["code_verifier"] = Verifier, ["client_id"] = Slug, ["client_secret"] = i.StandardSecret,
        }));
        var json = await exchange.Content.ReadAsStringAsync();
        Assert.True(exchange.StatusCode == HttpStatusCode.OK, json);
        var idToken = JsonDocument.Parse(json).RootElement.GetProperty("id_token").GetString()!;
        var keys = new JsonWebKeySet(await service.Client.GetStringAsync("/oidc/jwks")).GetSigningKeys();
        var checkedToken = await new JsonWebTokenHandler().ValidateTokenAsync(idToken, new TokenValidationParameters { ValidIssuer = Issuer, ValidAudience = Slug, IssuerSigningKeys = keys, ValidAlgorithms = ["RS256"] });
        Assert.True(checkedToken.IsValid, checkedToken.Exception?.Message);
        Assert.Equal("owner", ((JsonWebToken)checkedToken.SecurityToken).GetPayloadValue<string>("role"));          // the copied pin makes him the owner: the first declared role of a standard client without a row (decision 124)
    }

    // ---- what is refused ----

    [Fact]
    public async Task A_target_that_holds_people_is_refused_without_replace_and_replaced_with_it()
    {
        await using var i = await Install.CreateAsync();
        Assert.True((await CopyAsync(i.Env(), "--to", i.Service.Connection)).Exit == 0);
        await i.Service.AddPersonAsync("made-only-at-the-service", "member");
        var before = await CountAsync(i.Service, "select count(*) from users");

        var refused = await CopyAsync(i.Env(), "--to", i.Service.Connection);
        Assert.Equal(1, refused.Exit);
        Assert.Contains("target_has_people", refused.Error);
        Assert.Equal(before, await CountAsync(i.Service, "select count(*) from users"));          // nothing was written
        Assert.Equal(1, await CountAsync(i.Service, "select count(*) from users where name = 'made-only-at-the-service'"));

        var replaced = await CopyAsync(i.Env(), "--to", i.Service.Connection, "--replace");
        Assert.True(replaced.Exit == 0, replaced.Output + replaced.Error);
        Assert.Equal(before - 1, await CountAsync(i.Service, "select count(*) from users"));
        Assert.Equal(0, await CountAsync(i.Service, "select count(*) from users where name = 'made-only-at-the-service'"));
        Assert.All(Lines(replaced.Output), l => Assert.True(l.Same, l.Table));
    }

    [Fact]
    public async Task A_key_that_does_not_fit_takes_everything_back_and_the_key_is_never_printed()
    {
        await using var i = await Install.CreateAsync();
        var other = Convert.ToBase64String(Enumerable.Repeat((byte)9, 32).ToArray());
        var run = await CopyAsync(i.Env(other), "--to", i.Service.Connection);
        Assert.Equal(1, run.Exit);
        Assert.Contains("sealed_unreadable", run.Error);
        Assert.Equal(0, await CountAsync(i.Service, "select count(*) from users"));          // nothing was kept
        Assert.DoesNotContain(other, run.Output + run.Error);
        Assert.DoesNotContain(AppKit.Key, run.Output + run.Error);

        var fits = await CopyAsync(i.Env(), "--to", i.Service.Connection);
        Assert.DoesNotContain(AppKit.Key, fits.Output + fits.Error);
        Assert.Contains("0 do not open", fits.Output);
    }

    [Fact]
    public async Task A_wrong_call_a_database_that_was_never_started_and_the_same_database_are_refused_and_change_nothing()
    {
        await using var i = await Install.CreateAsync();
        Assert.Equal(2, (await CopyAsync(i.Env())).Exit);
        Assert.Equal(2, (await CopyAsync(i.Env(), "--to", i.Service.Connection, "--to-file", "x")).Exit);
        Assert.Equal(2, (await CopyAsync(i.Env(), "--to", i.Service.Connection, "--bogus")).Exit);
        Assert.Equal(2, (await CopyAsync(i.Env(), "--to", i.Service.Connection, "--replace", "--replace")).Exit);

        var same = await CopyAsync(i.Env(), "--to", i.Julos.Connection);
        Assert.Equal(1, same.Exit);
        Assert.Contains("same_database", same.Error);
        Assert.Equal(1, await CountAsync(i.Julos, "select count(*) from hosts"));

        // a schema where the service never ran has no tables
        var bare = "t_" + Guid.NewGuid().ToString("N");
        await using (var admin = NpgsqlDataSource.Create(AppKit.Database())) await admin.CreateCommand($"create schema {bare}").ExecuteNonQueryAsync();
        try
        {
            var connection = new NpgsqlConnectionStringBuilder(AppKit.Database()) { SearchPath = bare }.ConnectionString;
            var notReady = await CopyAsync(i.Env(), "--to", connection);
            Assert.Equal(1, notReady.Exit);
            Assert.Contains("target_not_ready:users", notReady.Error);
            Assert.DoesNotContain("Password", notReady.Error + notReady.Output);          // the connection is never said
        }
        finally { await using var admin = NpgsqlDataSource.Create(AppKit.Database()); await admin.CreateCommand($"drop schema {bare} cascade").ExecuteNonQueryAsync(); }

        // the connection may come from a file (a process list shows an argument)
        var file = Path.Combine(Path.GetTempPath(), "signin-copy-" + Guid.NewGuid().ToString("N") + ".txt");
        await File.WriteAllTextAsync(file, i.Service.Connection + "\n");
        try { Assert.Equal(0, (await CopyAsync(i.Env(), "--to-file", file)).Exit); }
        finally { File.Delete(file); }
        Assert.Equal(1, await CountAsync(i.Service, "select count(*) from passkeys"));
    }

    [Fact]
    public async Task The_same_database_under_another_name_is_refused_by_what_the_server_says_and_a_JulOS_database_is_never_written_toward()
    {
        await using var i = await Install.CreateAsync();
        // the same schema of the same server, named by localhost instead of 127.0.0.1: the strings differ, the database is one
        var other = new NpgsqlConnectionStringBuilder(i.Julos.Connection);
        Assert.Equal("127.0.0.1", other.Host);
        other.Host = "localhost";
        foreach (var args in new[] { new[] { "--to", other.ConnectionString, "--replace" }, ["--to", other.ConnectionString, "--reverse"] })
        {
            var same = await CopyAsync(i.Env(), args);
            Assert.Equal(1, same.Exit);
            Assert.Contains("same_database", same.Error);
        }
        Assert.Equal(1, await CountAsync(i.Julos, "select count(*) from hosts"));
        Assert.Equal(3, await CountAsync(i.Julos, "select count(*) from users"));          // nothing was emptied

        // another JulOS (its own tables hold hosts, the vault, tools) is no target of the way forward, and no source of the way back
        await using var otherJulos = await AppKit.StartAsync(background: false);
        var toJulos = await CopyAsync(i.Env(), "--to", otherJulos.Connection, "--replace");
        Assert.Equal(1, toJulos.Exit);
        Assert.Contains("target_is_julos", toJulos.Error);
        var fromJulos = await CopyAsync(i.Env(), "--to", otherJulos.Connection, "--reverse");
        Assert.Equal(1, fromJulos.Exit);
        Assert.Contains("source_is_julos", fromJulos.Error);
        Assert.Equal(0, await CountAsync(otherJulos, "select count(*) from users"));
        Assert.Equal(3, await CountAsync(i.Julos, "select count(*) from users"));

        // the service itself is neither
        Assert.Equal(0, (await CopyAsync(i.Env(), "--to", i.Service.Connection)).Exit);
    }

    [Fact]
    public async Task A_server_without_a_secret_key_copies_nothing_and_makes_no_key_and_no_flag_changes_that()
    {
        await using var i = await Install.CreateAsync();
        var empty = Directory.CreateTempSubdirectory("signin-copy-nokey-");
        try
        {
            Func<string, string?> noKey = name => name switch { "BASE_DB" => i.Julos.Connection, "BASE_DATA" => empty.FullName, _ => null };
            foreach (var args in new[] { new[] { "--to", i.Service.Connection }, ["--to", i.Service.Connection, "--replace"], ["--to", i.Service.Connection, "--reverse"] })
            {
                var run = await CopyAsync(noKey, args);
                Assert.Equal(1, run.Exit);
                Assert.Contains("no_key", run.Error);
                Assert.Empty(run.Output);
            }
            Assert.Empty(empty.GetFileSystemInfos());          // the command made no key file either
            Assert.Equal(0, await CountAsync(i.Service, "select count(*) from users"));
            Assert.Equal(3, await CountAsync(i.Julos, "select count(*) from users"));
            // an unknown flag that might switch the check off is a wrong call
            Assert.Equal(2, (await CopyAsync(noKey, "--to", i.Service.Connection, "--no-seal-check")).Exit);
        }
        finally { empty.Delete(true); }
    }

    [Fact]
    public async Task A_failure_of_the_database_says_only_the_SQLSTATE_and_the_table()
    {
        await using var i = await Install.CreateAsync();
        Assert.True((await CopyAsync(i.Env(), "--to", i.Service.Connection)).Exit == 0);
        // two different people with one name under the unique index of the names (lower case): the write of the way back fails inside the database
        await i.Julos.AddPersonAsync("colliding-name", "member");
        await i.Service.AddPersonAsync("Colliding-Name", "member");
        var julosBefore = await CountAsync(i.Julos, "select count(*) from users");
        var run = await CopyAsync(i.Env(), "--to", i.Service.Connection, "--reverse");
        Assert.Equal(1, run.Exit);
        Assert.Equal("signin-copy: nothing was changed: database:23505 table:users", run.Error.Trim());
        Assert.DoesNotContain("olliding", run.Output + run.Error);          // no value of a row, no message, no detail
        Assert.DoesNotContain("constraint", run.Output + run.Error);
        Assert.Equal(julosBefore, await CountAsync(i.Julos, "select count(*) from users"));          // and nothing was kept

        // a database that does not exist: a SQLSTATE and no table, never the connection
        var missing = new NpgsqlConnectionStringBuilder(i.Service.Connection) { Database = "no_such_database_" + Guid.NewGuid().ToString("N") }.ConnectionString;
        var gone = await CopyAsync(i.Env(), "--to", missing);
        Assert.Equal(1, gone.Exit);
        Assert.Equal("signin-copy: nothing was changed: database:3D000 table:-", gone.Error.Trim());
        Assert.DoesNotContain(new NpgsqlConnectionStringBuilder(i.Service.Connection).Password!, gone.Output + gone.Error);
    }

    [Fact]
    public async Task The_service_does_not_serve_the_outside_sign_in_door_and_the_copy_says_so_when_JulOS_holds_outside_people()
    {
        // the fact the doc states: no provider is named by the service, so the base maps none of the outside doors (POST /outside/{provider}/connect, GET /outside/{provider}/callback)
        Assert.Null(JulOS.SignIn.SignInHost.Options.Outside);
        await using var i = await Install.CreateAsync();
        var quiet = await CopyAsync(i.Env(), "--to", i.Service.Connection);
        Assert.True(quiet.Exit == 0, quiet.Output + quiet.Error);
        Assert.DoesNotContain("note:", quiet.Output);          // nobody of the made-up install comes in from outside

        await i.Julos.Data.ExecAsync("update users set oidc_issuer = 'https://idp.example.com', oidc_sub = 'made-up-subject' where id = $1", CancellationToken.None, i.Member);
        Assert.Equal(1, await CountAsync(i.Julos, "select count(*) from users where outside"));
        var loud = await CopyAsync(i.Env(), "--to", i.Service.Connection, "--replace");
        Assert.True(loud.Exit == 0, loud.Output + loud.Error);          // a note, not a refusal: the people are copied
        Assert.Matches(@"(?m)^note: 1 person\(s\) of JulOS sign in through an outside provider and 0 connection\(s\) .*does not serve the outside sign-in door", loud.Output);
        Assert.Equal(1, await CountAsync(i.Service, "select count(*) from users where oidc_sub = 'made-up-subject'"));
        Assert.DoesNotContain("made-up-subject", loud.Output + loud.Error);
        // the way back says nothing of it (the service is the source there)
        Assert.DoesNotContain("note:", (await CopyAsync(i.Env(), "--to", i.Service.Connection, "--reverse")).Output);
    }

    // ---- the way back ----

    [Fact]
    public async Task The_way_back_round_trips_what_changed_in_the_service_writes_no_instance_setting_and_keeps_every_row_that_is_JulOS_own()
    {
        await using var i = await Install.CreateAsync();
        Assert.True((await CopyAsync(i.Env(), "--to", i.Service.Connection)).Exit == 0);

        // the service runs for a while: a new person, a changed password, a new role, a history line, and its settings are changed there (they must not travel back)
        var added = await i.Service.AddPersonAsync("made-at-the-service", "member");
        var accounts = i.Service.App.Services.GetRequiredService<AccountService>();
        var users = i.Service.App.Services.GetRequiredService<UserStore>();
        await users.SetPasswordAsync(i.Owner, await i.Service.App.Services.GetRequiredService<PasswordHasher>().HashAsync(Password + "-changed"), endSessions: false, CancellationToken.None);
        await i.Service.Data.ExecAsync("update oidc_roles set role = 'admin' where user_id = $1 and app_id = (select id from oidc_apps where client_id = 'abcdefabcdefabcdefabcdefabcdefab')", CancellationToken.None, i.Member);
        Assert.True((await accounts.LoginAsync("the-owner", Password + "-changed", null, AppKit.Ip, "test agent")).Ok);
        foreach (var (key, value) in new[] { ("oidc.owner", added.Id.ToString()), ("site.address", "https://elsewhere.example.com"), ("people.registration", "open"), ("proxy.trusted", "192.0.2.77") })
            await i.Service.Data.ExecAsync("insert into instance_settings (key, value) values ($1, to_jsonb($2::text)) on conflict (key) do update set value = excluded.value", CancellationToken.None, key, value);
        var settingsOfJulos = "select coalesce(md5(string_agg(key || value::text, '|' order by key)), '') from instance_settings";
        var settingsBefore = await i.Julos.Data.ScalarAsync<string>(settingsOfJulos, CancellationToken.None);
        var viewAtService = "select coalesce(md5(string_agg(id::text || name || password_hash || array_to_string(roles, ','), '|' order by id)), '') from users";

        // --replace has no meaning on the way back: it never deletes
        Assert.Equal(2, (await CopyAsync(i.Env(), "--to", i.Service.Connection, "--reverse", "--replace")).Exit);
        Assert.Equal(0, await CountAsync(i.Julos, "select count(*) from users where name = 'made-at-the-service'"));

        // JulOS holds people and the way back needs no flag: it writes by key
        var back = await CopyAsync(i.Env(), "--to", i.Service.Connection, "--reverse");
        Assert.True(back.Exit == 0, back.Output + back.Error);
        Assert.Contains("back into JulOS", back.Output);
        var lines = Lines(back.Output);
        Assert.Equal(CopyPlan.Back.Select(t => t.Name), lines.Select(l => l.Table));
        Assert.All(lines, l => { Assert.True(l.Same, l.Table); Assert.Equal(l.SourceHash, l.TargetHash); });
        Assert.Equal(CopyPlan.Back.Count, Regex.Matches(back.Output, @"^\w+\s+only in JulOS\s+0 rows \(kept\)$", RegexOptions.Multiline).Count);

        // JulOS has what the service made, as the service had it
        Assert.Equal(await i.Service.Data.ScalarAsync<string>(viewAtService, CancellationToken.None), await i.Julos.Data.ScalarAsync<string>(viewAtService, CancellationToken.None));
        Assert.Equal(1, await CountAsync(i.Julos, "select count(*) from users where id = $1", added.Id));
        Assert.Equal("admin", await i.Julos.Data.ScalarAsync<string>("select role from oidc_roles where user_id = $1 and app_id = (select id from oidc_apps where client_id = 'abcdefabcdefabcdefabcdefabcdefab')", CancellationToken.None, i.Member));
        // JulOS keeps its own settings: not one instance setting was written (the owner pin, the address, the registration mode, the trusted proxies), and the one of the AI app is there
        Assert.Equal(settingsBefore, await i.Julos.Data.ScalarAsync<string>(settingsOfJulos, CancellationToken.None));
        Assert.Equal(i.Owner.ToString(), await i.Julos.Data.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'oidc.owner'", CancellationToken.None));
        Assert.Equal(Issuer, await i.Julos.Data.ScalarAsync<string>("select value #>> '{}' from instance_settings where key = 'site.address'", CancellationToken.None));
        Assert.Equal(1, await CountAsync(i.Julos, "select count(*) from instance_settings where key = 'tools.ai_origin'"));
        // and nothing that is JulOS's own went with the people: the machine of the owner, the person setting of the AI app, the session of the owner
        Assert.Equal(1, await CountAsync(i.Julos, "select count(*) from hosts where user_id = $1", i.Owner));
        Assert.Equal(1, await CountAsync(i.Julos, "select count(*) from user_settings where key = 'ai.tools'"));
        Assert.True(await CountAsync(i.Julos, "select count(*) from sessions where user_id = $1", i.Owner) >= 1);

        // the whole way and back again: the second copy forward agrees too
        var again = await CopyAsync(i.Env(), "--to", i.Service.Connection, "--replace");
        Assert.True(again.Exit == 0, again.Output + again.Error);
    }

    [Fact]
    public async Task The_way_back_deletes_nothing_it_keeps_what_only_JulOS_has_and_says_how_many()
    {
        await using var i = await Install.CreateAsync();
        Assert.True((await CopyAsync(i.Env(), "--to", i.Service.Connection)).Exit == 0);
        // a person JulOS made after the copy, with a machine and a session; and a person the service deleted although JulOS still has them
        var only = await i.Julos.AddPersonAsync("only-in-julos", "member");
        await i.Julos.Data.ExecAsync("insert into hosts (user_id, name) values ($1, 'their machine')", CancellationToken.None, only.Id);
        await i.Julos.App.Services.GetRequiredService<SessionStore>().CreateAsync(only.Id, AppKit.Ip, "test agent");
        await i.Service.Data.ExecAsync("delete from users where id = $1", CancellationToken.None, i.Member);
        await i.Service.AddPersonAsync("made-at-the-service", "member");
        var sessionsBefore = await CountAsync(i.Julos, "select count(*) from sessions");

        var back = await CopyAsync(i.Env(), "--to", i.Service.Connection, "--reverse");
        Assert.True(back.Exit == 0, back.Output + back.Error);
        Assert.Equal(1, await CountAsync(i.Julos, "select count(*) from users where id = $1", only.Id));          // the person stays
        Assert.Equal(1, await CountAsync(i.Julos, "select count(*) from users where id = $1", i.Member));          // so does the one the service lacks
        Assert.Equal(1, await CountAsync(i.Julos, "select count(*) from users where name = 'made-at-the-service'"));          // and what the service made came
        Assert.Equal(1, await CountAsync(i.Julos, "select count(*) from hosts where user_id = $1", only.Id));          // with what hangs on them
        Assert.Equal(1, await CountAsync(i.Julos, "select count(*) from hosts where user_id = $1", i.Owner));
        Assert.Equal(sessionsBefore, await CountAsync(i.Julos, "select count(*) from sessions"));          // no cascade touched a session
        Assert.Matches(@"(?m)^users\s+only in JulOS\s+2 rows \(kept\)$", back.Output);          // the two rows only JulOS has, said as information
        Assert.All(Lines(back.Output), l => Assert.True(l.Same, l.Table));
    }
}
