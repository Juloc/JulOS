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
        await Run(conn,
            "insert into security_audit (at, user_name, event, detail) values ('2024-05-01T10:00:00Z', 'test-owner', 'oidc.owner.set', 'test-owner'), ('2024-05-02T10:00:00Z', 'test-member', 'backup_key.set', null), " +
            "('2024-05-03T10:00:00Z', 'test-owner', 'confirm_mode.set', 'always'), ('2024-01-15T10:00:00Z', 'test-member', 'hosts.set', 'before the member existed'), ('2024-05-04T10:00:00Z', 'Nobody', 'proxies.set', null)");
    }

    private static async Task AddPerson(NpgsqlConnection conn, Guid id, string name, string password, string totp, bool confirmed, long step, string created, Guid sub) =>
        await Run(conn, "insert into users (id, name, password_hash, totp_secret, totp_confirmed, totp_last_step, created_at, oidc_sub) values ($1, $2, $3, $4, $5, $6, $7::timestamptz, $8)",
            id, name, OldHash(password), totp, confirmed, step, created, sub);

    /// <summary>The old SecretBox of JulOS, written out again: nonce (12) + tag (16) + cipher text, AES-256-GCM, the id of the person as associated data, "enc1:" and Base64 in front of it in the table.</summary>
    public static string Seal(Guid id, string secret)
    {
        var data = Encoding.UTF8.GetBytes(secret);
        var result = new byte[12 + 16 + data.Length];
        RandomNumberGenerator.Fill(result.AsSpan(0, 12));
        using var aes = new AesGcm(OldKeyBytes, 16);
        aes.Encrypt(result.AsSpan(0, 12), data, result.AsSpan(28), result.AsSpan(12, 16), id.ToByteArray());
        return "enc1:" + Convert.ToBase64String(result);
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
