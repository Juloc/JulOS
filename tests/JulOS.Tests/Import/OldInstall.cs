using System.Security.Cryptography;
using System.Text;
using Konscious.Security.Cryptography;
using Npgsql;

namespace JulOS.Tests.Import;

/// <summary>
/// A made-up old JulOS for the import tests: a throwaway database with the old tables (a frozen copy of five of the old migrations) and invented people. It is written the way the OLD code wrote
/// (the sealing of the authenticator secret and the password hash are copies of the old algorithms, not calls into the base), so a test that reads it through the base proves the formats agree.
/// Nobody here is a real person; every password and secret is a throwaway value (SEC-06).
/// </summary>
internal sealed class OldInstall : IAsyncDisposable
{
    public static readonly byte[] OldKeyBytes = Enumerable.Repeat((byte)3, 32).ToArray();
    public static readonly string OldKey = Convert.ToBase64String(OldKeyBytes);

    public static readonly Guid OwnerId = Guid.Parse("11111111-0000-4000-8000-000000000001"), MemberId = Guid.Parse("11111111-0000-4000-8000-000000000002"),
        GuestId = Guid.Parse("11111111-0000-4000-8000-000000000003"), PendingId = Guid.Parse("11111111-0000-4000-8000-000000000004");
    public static readonly Guid OwnerSub = Guid.Parse("22222222-0000-4000-8000-000000000001"), MemberSub = Guid.Parse("22222222-0000-4000-8000-000000000002"),
        GuestSub = Guid.Parse("22222222-0000-4000-8000-000000000003"), PendingSub = Guid.Parse("22222222-0000-4000-8000-000000000004");

    public const string OwnerPassword = "owner-throwaway-1", MemberPassword = "member-throwaway-2", GuestPassword = "guest-throwaway-3";
    public const string OwnerSecret = "JBSWY3DPEHPK3PXP", MemberSecret = "KRSXG5CTMVRXEZLU", GuestSecret = "MFRGGZDFMZTWQ2LK";
    public const string MemberRecoveryCode = "ABCD-EFGH-JKLM-NPQR";
    public static readonly byte[] MemberCredential = [.. Enumerable.Range(1, 32).Select(i => (byte)i)];

    // the sign-in centre of the old JulOS: two apps (one of them blocked), roles, a retired and an active signing key, and the address
    public static readonly Guid AppId = Guid.Parse("55555555-0000-4000-8000-000000000001"), BlockedAppId = Guid.Parse("55555555-0000-4000-8000-000000000002");
    public static readonly Guid ActiveKeyId = Guid.Parse("66666666-0000-4000-8000-000000000001"), RetiredKeyId = Guid.Parse("66666666-0000-4000-8000-000000000002");
    public const string AppClientId = "0123456789abcdef0123456789abcdef", BlockedClientId = "fedcba9876543210fedcba9876543210";
    public const string AppSecret = "app-secret-throwaway-1", AppReturn = "https://app.example.com/signin-callback", AppLogoutReturn = "https://app.example.com/signed-out", AppBackchannel = "https://app.example.com/backchannel-logout";
    public const string IssuerAddress = "https://julos.example.com", ActiveKid = "old-active-kid", RetiredKid = "old-retired-kid";

    /// <summary>The private key of the old active signing key (PKCS#8, Base64), made once per run: a made-up key, signs nothing real.</summary>
    public static readonly string ActiveKeyPkcs8 = MakeKey(out ActivePublic);
    public static readonly byte[] ActivePublic;
    public static readonly byte[] RetiredPublic = MakePublic();

    private static string MakeKey(out byte[] publicKey)
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        publicKey = ec.ExportSubjectPublicKeyInfo();
        return Convert.ToBase64String(ec.ExportPkcs8PrivateKey());
    }

    private static byte[] MakePublic()
    {
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        return ec.ExportSubjectPublicKeyInfo();
    }

    private readonly string _admin;
    public string Database { get; } = "old_" + Guid.NewGuid().ToString("N");

    /// <summary>The connection string of the staging database: no pool, so no connection of the test stays open behind the import's back.</summary>
    public string Connection { get; }

    private OldInstall(string admin)
    {
        _admin = admin;
        Connection = new NpgsqlConnectionStringBuilder(admin) { Database = Database, Pooling = false }.ConnectionString;
    }

    public static async Task<OldInstall> CreateAsync(string adminConnection, bool seed = true)
    {
        var admin = new NpgsqlConnectionStringBuilder(adminConnection) { Pooling = false }.ConnectionString;
        var old = new OldInstall(admin);
        await using (var conn = new NpgsqlConnection(admin)) { await conn.OpenAsync(); await Run(conn, $"create database \"{old.Database}\""); }
        await using (var conn = new NpgsqlConnection(old.Connection))
        {
            await conn.OpenAsync();
            await Run(conn, await File.ReadAllTextAsync(Path.Combine(AppContext.BaseDirectory, "Import", "old-schema.sql")));
            if (seed) await old.SeedAsync(conn);
        }
        return old;
    }

    /// <summary>Four people (an owner, a member, a guest whose secret is still plain text as an old start without a key left it, and one whose authenticator was never confirmed), codes, two passkeys, five history lines.</summary>
    private async Task SeedAsync(NpgsqlConnection conn)
    {
        await AddPerson(conn, OwnerId, "test-owner", OwnerPassword, Seal(OwnerId, OwnerSecret), true, 5, "2024-01-01T10:00:00Z", OwnerSub);
        await AddPerson(conn, MemberId, "test-member", MemberPassword, Seal(MemberId, MemberSecret), true, 0, "2024-02-01T10:00:00Z", MemberSub);
        await AddPerson(conn, GuestId, "test-guest", GuestPassword, GuestSecret, true, 0, "2024-03-01T10:00:00Z", GuestSub);
        await AddPerson(conn, PendingId, "test-pending", "pending-throwaway-4", Seal(PendingId, "GEZDGNBVGY3TQOJQ"), false, 0, "2024-04-01T10:00:00Z", PendingSub);

        await Run(conn, "insert into recovery_codes (user_id, code_hash) values ($1, $2), ($1, $3), ($4, $5)", MemberId, OldRecoveryHash(MemberRecoveryCode), OldRecoveryHash("STUV-WXYZ-2345-6789"), PendingId, OldRecoveryHash("QQQQ-QQQQ-QQQQ-QQQQ"));
        await Run(conn,
            "insert into passkeys (id, user_id, credential_id, public_key, sign_count, name, aaguid, backup_eligible, backed_up, created_at, last_used_at) values " +
            "($1, $2, $3, $4, 7, 'Test phone', $5, true, true, '2024-02-02T10:00:00Z', '2024-02-03T10:00:00Z'), ($6, $7, $8, $9, 0, 'Pending key', null, false, false, '2024-04-02T10:00:00Z', null)",
            Guid.Parse("33333333-0000-4000-8000-000000000001"), MemberId, MemberCredential, new byte[] { 1, 2, 3, 4, 5 }, Guid.Parse("44444444-0000-4000-8000-000000000001"),
            Guid.Parse("33333333-0000-4000-8000-000000000002"), PendingId, new byte[16], new byte[] { 9, 9 });
        await Run(conn, "insert into instance_settings (key, value) values ('oidc.owner', to_jsonb($1::text))", OwnerId.ToString());
        await SeedIssuerAsync(conn);
        await Run(conn,
            "insert into security_audit (at, user_name, event, detail) values ('2024-05-01T10:00:00Z', 'test-owner', 'oidc.owner.set', 'test-owner'), ('2024-05-02T10:00:00Z', 'test-member', 'backup_key.set', null), " +
            "('2024-05-03T10:00:00Z', 'test-owner', 'confirm_mode.set', 'always'), ('2024-01-15T10:00:00Z', 'test-member', 'hosts.set', 'before the member existed'), ('2024-05-04T10:00:00Z', 'Nobody', 'proxies.set', null)");
    }

    public static readonly Guid LiveLinkId = Guid.Parse("77777777-0000-4000-8000-000000000001"), EndedLinkId = Guid.Parse("77777777-0000-4000-8000-000000000002"), PlainLinkId = Guid.Parse("77777777-0000-4000-8000-000000000003");
    public static readonly Guid AiEntryId = Guid.Parse("88888888-0000-4000-8000-000000000001");
    public const string LiveOrigin = "https://app.example.com", EndedOrigin = "https://ended.example.com", PlainOrigin = "https://plain.example.com";
    public const string OldKeyPlain = "jos_ai_throwaway_key_1";

    /// <summary>Three links as the old code wrote them: a live one with the rights ai, signin, notify and bindings (and a sign-in client, an entry at the AI app, generation 3), one that ended, one live without a key row (scopes empty), a key of an app with no link, and a notify choice.</summary>
    public async Task AddLinksAsync()
    {
        await using var conn = new NpgsqlConnection(Connection);
        await conn.OpenAsync();
        var aiId = Guid.Parse("99999999-0000-4000-8000-000000000001");
        await Run(conn, "insert into ai_apps (id, name, key_hash, key_hint, scopes) values ($1, 'Test App', $2, 'jos_ai_…_1', $3), ($4, 'Ended', $5, 'jos_ai_…_2', $3), ($6, 'Loose', $7, 'jos_ai_…_3', $3)",
            aiId, SHA256.HashData(Encoding.UTF8.GetBytes(OldKeyPlain)), new[] { "ai", "signin", "notify", "bindings" }, Guid.Parse("99999999-0000-4000-8000-000000000002"), SHA256.HashData("other-key"u8.ToArray()),
            Guid.Parse("99999999-0000-4000-8000-000000000003"), SHA256.HashData("loose-key"u8.ToArray()));
        await Run(conn,
            "insert into app_links (id, origin, name, ai_app_id, oidc_app_id, return_uri, linked_at, revoked_at, ai_remote_id, generation) values " +
            "($1, $2, 'Test App', $3, $4, 'https://app.example.com/back', '2024-07-01T10:00:00Z', null, $5, 3), " +
            "($6, $7, 'Ended', $8, null, '', '2024-07-02T10:00:00Z', '2024-07-03T10:00:00Z', null, 1), " +
            "($9, $10, 'Plain', null, $11, '', '2024-07-04T10:00:00Z', null, null, 1)",
            LiveLinkId, LiveOrigin, aiId, AppId, AiEntryId, EndedLinkId, EndedOrigin, Guid.Parse("99999999-0000-4000-8000-000000000002"), PlainLinkId, PlainOrigin, BlockedAppId);
        await Run(conn, "insert into app_notify_choice (user_id, ai_app_id, choice) values ($1, $2, 'app')", MemberId, aiId);
    }

    public static readonly Guid OwnerHostId = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001"), MemberHostId = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000002"), BareHostId = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000003"), PendingHostId = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000004");
    public const string OwnerAgentToken = "jat_throwaway_owner_agent_token_0001", MemberAgentToken = "jat_throwaway_member_agent_token_0002", PendingAgentToken = "jat_throwaway_pending_agent_token_0003";

    /// <summary>The old hash of a token (SHA-256 of the ASCII text, lower-case hex), written out again.</summary>
    public static string OldTokenHash(string token) => Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(token)));

    /// <summary>
    /// The machines as the old code wrote them: the owner's desktop with an agent (auto update on, level "updates"), the member's server with a host agent and a machine without an agent, the unconfirmed leftover's machine with an agent (left out with the person),
    /// an open enrolment code and two saved connections (counted, never carried).
    /// </summary>
    public async Task AddHostsAsync()
    {
        await using var conn = new NpgsqlConnection(Connection);
        await conn.OpenAsync();
        await Run(conn, "insert into hosts (id, user_id, name, sort, created_at) values ($1, $2, 'Test Desktop', 0, '2024-08-01T10:00:00Z'), ($3, $4, 'Test Server', 0, '2024-08-02T10:00:00Z'), ($5, $4, 'Test Bare', 1, '2024-08-03T10:00:00Z'), ($6, $7, 'Test Leftover', 0, '2024-08-04T10:00:00Z')",
            OwnerHostId, OwnerId, MemberHostId, MemberId, BareHostId, PendingHostId, PendingId);
        await Run(conn,
            "insert into agents (host_id, user_id, token_hash, created_at, last_seen, version, platform, hostname, os, auto_update, control) values " +
            "($1, $2, $3, '2024-08-01T11:00:00Z', '2024-08-09T10:00:00Z', '0.7.1', 'linux', 'test-desktop', 'Test OS 1', true, 'updates'), " +
            "($4, $5, $6, '2024-08-02T11:00:00Z', '2024-08-09T11:00:00Z', '0.5.0', 'linux-host', 'test-server', 'Test OS 2', false, 'read'), " +
            "($7, $8, $9, '2024-08-04T11:00:00Z', null, '0.5.0', 'linux-host', null, null, false, 'read')",
            OwnerHostId, OwnerId, OldTokenHash(OwnerAgentToken), MemberHostId, MemberId, OldTokenHash(MemberAgentToken), PendingHostId, PendingId, OldTokenHash(PendingAgentToken));
        await Run(conn, "insert into agent_codes (code_hash, host_id, user_id, expires_at) values ($1, $2, $3, now() + interval '5 minutes')", OldTokenHash("ABCDEFGHJK"), BareHostId, MemberId);
        await Run(conn, "insert into connections (user_id, name, kind, host, port, username, host_id) values ($1, 'Test RDP', 'desktop', '192.0.2.10', 3389, 'test', $2), ($1, 'Test SSH', 'terminal', '192.0.2.11', 22, 'test', $2)", MemberId, MemberHostId);
    }

    /// <summary>
    /// Settings as the old code wrote them: the owner has a mix (language, a theme with a chosen colour, an appearance with an accent and a left dock, a key bar, desktop icons, a pause switch of the host actions), the member a theme with the old default colour, a wrong
    /// language and a refused proxy-less appearance, the leftover (not carried) one setting; the installation has proxies, a step-up window, the backup's recovery key, an empty second list and a key the old code never wrote. Plus two wallpaper rows.
    /// </summary>
    public async Task AddSettingsAsync()
    {
        await using var conn = new NpgsqlConnection(Connection);
        await conn.OpenAsync();
        await Run(conn, "insert into instance_settings (key, value) values ('security.trustedProxies', '[\"192.0.2.0/24\", \"198.51.100.7\"]'::jsonb), ('security.stepUp', '{\"enabled\": true, \"minutes\": 20}'::jsonb), " +
            "('backup.recovery', '{\"wrapped\": \"x\"}'::jsonb), ('modules.switches', '{\"caddy\": true}'::jsonb), ('mcp.enabled', 'true'::jsonb), ('made.up.key', '1'::jsonb)");
        await Run(conn, "insert into user_settings (user_id, key, value) values " +
            "($1, 'lang', '{\"lang\": \"en\"}'::jsonb), ($1, 'theme', '{\"seed\": \"#336699\", \"scheme\": \"dark\"}'::jsonb), " +
            "($1, 'appearance', '{\"accent\": \"#ABCDEF\", \"bg\": \"aurora\", \"dock\": {\"side\": \"left\", \"mode\": \"always\"}}'::jsonb), " +
            "($1, 'keybar', '{\"rows\": []}'::jsonb), ($1, 'desktop.icons', '{\"items\": []}'::jsonb), ($1, 'hostActions', '{\"paused\": true}'::jsonb), ($1, 'person.made.up', '2'::jsonb), " +
            "($2, 'lang', '{\"lang\": \"klingon\"}'::jsonb), ($2, 'theme', '{\"seed\": \"#9a67ea\", \"scheme\": \"light\"}'::jsonb), ($2, 'appearance', '{\"bg\": \"scene\"}'::jsonb), " +
            "($3, 'lang', '{\"lang\": \"de\"}'::jsonb)",
            OwnerId, MemberId, PendingId);
        await Run(conn, "insert into user_wallpaper (user_id, content_type, data) values ($1, 'image/png', $3), ($2, 'image/png', $3)", OwnerId, MemberId, new byte[] { 1, 2, 3 });
    }

    /// <summary>A copy from before the per-person settings and the wallpapers: the two tables are not there.</summary>
    public async Task DropSettingsAsync()
    {
        await using var conn = new NpgsqlConnection(Connection);
        await conn.OpenAsync();
        await Run(conn, "drop table user_settings; drop table user_wallpaper");
    }

    public static readonly Guid RdpId = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000001"), SshId = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000002"), ScreenId = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000003"),
        LeftoverId = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000004"), BrokenId = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000005"), LostHostId = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000006");
    public const string HostLoginUser = "hostuser", HostLoginPassword = "host-login-throwaway-1", OwnConnectionPassword = "own-connection-throwaway-2";

    /// <summary>
    /// The saved connections as the old code wrote them (the columns of the old migrations 003 to 031 are added, the host logins of 020): the member's host has a login (user and sealed password, valid for one address). An RDP connection to that address takes the host login,
    /// an SSH connection to another address keeps its own login and password, a screen connection asks for its own login, the leftover's connection goes with the person, one has a password of another key, and one stands on a machine the new JulOS will not have.
    /// </summary>
    public async Task AddConnectionsAsync()
    {
        await AddHostsAsync();
        await using var conn = new NpgsqlConnection(Connection);
        await conn.OpenAsync();
        await Run(conn, "delete from connections");
        await Run(conn, "alter table connections add column secret bytea, add column host_key text, add column cert_fingerprint text, add column drive_share boolean not null default false, add column drive_write boolean not null default false, " +
            "add column domain text not null default '', add column notes text not null default '', add column keyboard_layout text not null default 'de', add column program text not null default 'shell', add column workdir text not null default '', " +
            "add column keep_alive boolean not null default false, add column custom_command text not null default '', add column own_login boolean not null default false, add column resolution text not null default '', add column performance boolean not null default false; " +
            "alter table connections drop constraint connections_kind_check; alter table connections add constraint connections_kind_check check (kind in ('desktop', 'terminal', 'screen', 'vnc')); " +
            "alter table hosts add column login_user text, add column login_secret bytea, add column login_targets text[] not null default '{}'");
        await Run(conn, "update hosts set login_user = $2, login_secret = $3, login_targets = $4 where id = $1", MemberHostId, HostLoginUser, SealBytes(MemberHostId, HostLoginPassword), new[] { "192.0.2.10" });
        await Run(conn, "insert into connections (id, user_id, name, kind, host, port, username, host_id, domain, notes, keyboard_layout, resolution, performance, drive_share, drive_write, cert_fingerprint, sort) values ($1, $2, 'Test RDP', 'desktop', '192.0.2.10', 3389, 'someone', $3, 'EXAMPLE', 'a note', 'en', '1280x720', true, true, true, 'AA:BB', 0)", RdpId, MemberId, MemberHostId);
        await Run(conn, "insert into connections (id, user_id, name, kind, host, port, username, host_id, secret, program, workdir, keep_alive, custom_command, host_key, sort) values ($1, $2, 'Test SSH', 'terminal', '192.0.2.11', 22, 'sshuser', $3, $4, 'custom', '/tmp', true, 'echo hi', 'SHA256:xyz', 1)", SshId, MemberId, MemberHostId, SealBytes(SshId, OwnConnectionPassword));
        await Run(conn, "insert into connections (id, user_id, name, kind, host, port, username, host_id, secret, own_login, sort) values ($1, $2, 'Test Screen', 'screen', '192.0.2.10', 5900, 'vncuser', $3, $4, true, 2)", ScreenId, MemberId, MemberHostId, SealBytes(ScreenId, OwnConnectionPassword));
        await Run(conn, "insert into connections (id, user_id, name, kind, host, port, username, host_id, sort) values ($1, $2, 'Test Leftover', 'desktop', '192.0.2.12', 3389, 'x', $3, 0)", LeftoverId, PendingId, PendingHostId);
        await Run(conn, "insert into connections (id, user_id, name, kind, host, port, username, host_id, secret, sort) values ($1, $2, 'Test Broken', 'terminal', '192.0.2.13', 22, 'x', $3, $4, 3)", BrokenId, MemberId, MemberHostId, new Base.Accounts.SecretBox(Convert.ToBase64String(new byte[32])).Encrypt("whatever", BrokenId));
        await Run(conn, "insert into connections (id, user_id, name, kind, host, port, username, host_id, sort) values ($1, $2, 'Test Lost Host', 'terminal', '192.0.2.14', 22, 'y', $3, 4)", LostHostId, MemberId, BareHostId);
    }

    /// <summary>A copy from before the machines (before the old migration 008): the tables are not there.</summary>
    public async Task DropHostsAsync()
    {
        await using var conn = new NpgsqlConnection(Connection);
        await conn.OpenAsync();
        await Run(conn, "alter table connections drop column host_id cascade; drop table agent_codes; drop table agents; drop table hosts cascade");
    }

    private static async Task SeedIssuerAsync(NpgsqlConnection conn)
    {
        await Run(conn, "insert into instance_settings (key, value) values ('oidc.issuer', to_jsonb($1::text))", IssuerAddress);
        await Run(conn,
            "insert into oidc_apps (id, name, client_id, secret_hash, redirect_uris, post_logout_uris, backchannel_uri, roles, enabled, created_at, secret_changed_at, backchannel_private) values " +
            "($1, 'Test App', $2, $3, $4, $5, $6, $7, true, '2024-06-01T10:00:00Z', '2024-06-02T10:00:00Z', false), " +
            "($8, 'Blocked App', $9, $10, $11, '{}', null, $12, false, '2024-06-03T10:00:00Z', '2024-06-03T10:00:00Z', true)",
            AppId, AppClientId, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes(AppSecret))), new[] { AppReturn }, new[] { AppLogoutReturn }, AppBackchannel, new[] { "user", "editor" },
            BlockedAppId, BlockedClientId, Convert.ToHexStringLower(SHA256.HashData(Encoding.UTF8.GetBytes("other-secret-throwaway"))), new[] { "https://blocked.example.com/cb" }, new[] { "user" });
        // a role for the member (carried), one for the guest in the blocked app, and one for the unconfirmed leftover (left out with the person)
        await Run(conn, "insert into oidc_roles (app_id, user_id, role) values ($1, $2, 'editor'), ($3, $4, 'user'), ($1, $5, 'user')", AppId, MemberId, BlockedAppId, GuestId, PendingId);
        await Run(conn, "insert into oidc_keys (id, kid, alg, public_key, private_sealed, created_at, retired_at) values ($1, $2, 'ES256', $3, null, '2024-01-05T10:00:00Z', '2024-06-05T10:00:00Z'), ($4, $5, 'ES256', $6, $7, '2024-06-05T10:00:00Z', null)",
            RetiredKeyId, RetiredKid, RetiredPublic, ActiveKeyId, ActiveKid, ActivePublic, SealBytes(ActiveKeyId, ActiveKeyPkcs8));
    }

    private static async Task AddPerson(NpgsqlConnection conn, Guid id, string name, string password, string totp, bool confirmed, long step, string created, Guid sub) =>
        await Run(conn, "insert into users (id, name, password_hash, totp_secret, totp_confirmed, totp_last_step, created_at, oidc_sub) values ($1, $2, $3, $4, $5, $6, $7::timestamptz, $8)",
            id, name, OldHash(password), totp, confirmed, step, created, sub);

    /// <summary>The old SecretBox of JulOS, written out again: nonce (12) + tag (16) + cipher text, AES-256-GCM, the id of the person as associated data, "enc1:" and Base64 in front of it in the table.</summary>
    public static string Seal(Guid id, string secret) => "enc1:" + Convert.ToBase64String(SealBytes(id, secret));

    /// <summary>The same sealing without the text form: what the old sign-in centre kept in a <c>bytea</c> column (its signing key).</summary>
    public static byte[] SealBytes(Guid id, string secret)
    {
        var data = Encoding.UTF8.GetBytes(secret);
        var result = new byte[12 + 16 + data.Length];
        RandomNumberGenerator.Fill(result.AsSpan(0, 12));
        using var aes = new AesGcm(OldKeyBytes, 16);
        aes.Encrypt(result.AsSpan(0, 12), data, result.AsSpan(28), result.AsSpan(12, 16), id.ToByteArray());
        return result;
    }

    /// <summary>The old PasswordHasher, written out again: argon2id$m=65536,t=3,p=1$salt$hash, the password normalised with FormKC.</summary>
    public static string OldHash(string password)
    {
        var salt = RandomNumberGenerator.GetBytes(16);
        using var argon = new Argon2id(Encoding.UTF8.GetBytes(password.Normalize(NormalizationForm.FormKC))) { Salt = salt, MemorySize = 65536, Iterations = 3, DegreeOfParallelism = 1 };
        return $"argon2id$m=65536,t=3,p=1${Convert.ToBase64String(salt)}${Convert.ToBase64String(argon.GetBytes(32))}";
    }

    /// <summary>The old RecoveryCodes.Hash: SHA-256 of the code without dashes and spaces in upper case, as lower-case hex.</summary>
    public static string OldRecoveryHash(string code) =>
        Convert.ToHexStringLower(SHA256.HashData(Encoding.ASCII.GetBytes(new string(code.Where(c => c is not ('-' or ' ')).Select(char.ToUpperInvariant).ToArray()))));

    private static async Task Run(NpgsqlConnection conn, string sql, params object[] args)
    {
        await using var cmd = new NpgsqlCommand(sql, conn);
        foreach (var a in args) cmd.Parameters.Add(new NpgsqlParameter { Value = a });
        await cmd.ExecuteNonQueryAsync();
    }

    public async ValueTask DisposeAsync()
    {
        await using var conn = new NpgsqlConnection(_admin);
        await conn.OpenAsync();
        await Run(conn, $"drop database if exists \"{Database}\" with (force)");
    }
}
