using System.Security.Cryptography;
using System.Text;
using Base.Accounts;
using Npgsql;

namespace JulOS.Backup;

/// <summary>
/// EVERY place of the schema that holds a value sealed with the secret key of the server (<see cref="SecretBox"/>), in ONE list (docs/BACKUP.md, decision 74). A restore on the command line opens each of them with the key that is to apply, inside the transaction of the
/// restore, and takes everything back when one does not open: a key that does not belong to the dump costs neither the database nor the old key. A new sealed column that is not here would be restored "successfully" and be unreadable afterwards, so a test
/// (<c>SealedColumnsTests</c>) walks the schema: every <c>bytea</c> column must be here or in <see cref="NotSealed"/> with its reason, and every call of <c>Encrypt</c> in the source must be in a file that this list knows.
/// <para>The associated data of each value (the owner the box binds it to) is rebuilt here from the row, exactly as the code that sealed it does; a test seals through the real stores and checks every row.</para>
/// </summary>
public static class SealedColumns
{
    /// <summary>One column (or one setting): the statement that gives the sealed value and what it is bound to, for each row. <see cref="Open"/> maps a row to the bytes and the owner, null for a row with nothing sealed.</summary>
    public sealed record Place(string Table, string Field, string Sql, Func<NpgsqlDataReader, (byte[] Sealed, Guid Owner)?> Read)
    {
        public string Name => Table + "." + Field;
    }

    /// <summary>The associated data the base builds from a purpose and a name (<c>AppConnectionStore.OwnerOf</c>): the first 16 bytes of the SHA-256 of <c>purpose|name</c>.</summary>
    internal static Guid Hashed(string text) => new(SHA256.HashData(Encoding.UTF8.GetBytes(text))[..16]);

    /// <summary>The associated data of the outside accounts (<c>OutsideStore.Owner</c>).</summary>
    internal static Guid Outside(string purpose, string provider, Guid? person) => Hashed($"outside:{provider}:{purpose}:{person?.ToString("D")}");

    /// <summary>The associated data of the push key pair (<c>PushStore.VapidAad</c>) and of the three settings of the hub (<c>HubSettings.SecretOwner</c>, <c>HubKeys.KeyOwner</c> and <c>AiKeyOwner</c>): fixed values of the base.</summary>
    internal static readonly Guid Vapid = new("6a756c6f-7300-4000-8000-707573680001"), HubSecret = new("3f6c2c4a-5f0e-4f4b-9d5e-0b0a4f1c7a11"), HubAppKey = new("3f6c2c4a-5f0e-4f4b-9d5e-0b0a4f1c7a12"), AiAppKey = new("3f6c2c4a-5f0e-4f4b-9d5e-0b0a4f1c7a13");

    private static Place Bytea(string table, string column, string where = "") =>
        new(table, column, $"select {column}, id from {table} where {column} is not null{where}", r => (r.GetFieldValue<byte[]>(0), r.GetGuid(1)));

    /// <summary>A Base64 text column bound to the id of its row (<see cref="Convert.FromBase64String"/> throws for a damaged value: that row counts as unreadable).</summary>
    private static Place Text(string table, string column, string idColumn = "id") =>
        new(table, column, $"select {column}, {idColumn} from {table} where {column} is not null", r => (Convert.FromBase64String(r.GetString(0)), r.GetGuid(1)));

    private static Place Setting(string key, Guid owner) =>
        new("instance_settings", "value (" + key + ")", $"select value #>> '{{}}' from instance_settings where key = '{key}'", r => r.IsDBNull(0) ? null : (Convert.FromBase64String(r.GetString(0)), owner));

    public static IReadOnlyList<Place> All { get; } =
    [
        // JulOS's own
        Bytea("oidc_keys", "private_sealed"),                       // the signing key of the sign-in centre (the id of the row)
        Bytea("tool_proposals", "args_sealed"),                     // the values of an AI's request, until it ends (the id of the row)
        Bytea("vault_entries", "value"),                            // the vault of the apps (the id of the row)
        Bytea("google_client", "secret_sealed"),                    // the one Google client of the owner (decision 144; the id of the row)
        // the accounts of the base
        Text("users", "totp_secret"),                               // the authenticator secret (the id of the person)
        new("connect_asks", "verifier_sealed", "select verifier_sealed, state_hash from connect_asks", r => (Convert.FromBase64String(r.GetString(0)), Hashed("ask|" + r.GetString(1)))),
        new("app_connections", "key_sealed", "select key_sealed, origin from app_connections where key_sealed is not null", r => (Convert.FromBase64String(r.GetString(0)), Hashed("connection|" + r.GetString(1).ToLowerInvariant()))),
        new("outside_clients", "secret_sealed", "select secret_sealed, provider from outside_clients", r => (Convert.FromBase64String(r.GetString(0)), Outside("client", r.GetString(1), null))),
        new("outside_flows", "verifier_sealed", "select verifier_sealed, provider, user_id from outside_flows", r => (Convert.FromBase64String(r.GetString(0)), Outside("verifier", r.GetString(1), r.GetGuid(2)))),
        new("outside_flows", "code_sealed", "select code_sealed, provider, user_id from outside_flows where code_sealed is not null", r => (Convert.FromBase64String(r.GetString(0)), Outside("code", r.GetString(1), r.GetGuid(2)))),
        new("outside_accounts", "refresh_sealed", "select refresh_sealed, provider, user_id from outside_accounts where refresh_sealed is not null", r => (Convert.FromBase64String(r.GetString(0)), Outside("refresh", r.GetString(1), r.GetGuid(2)))),
        new("outside_accounts", "access_sealed", "select access_sealed, provider, user_id from outside_accounts where access_sealed is not null", r => (Convert.FromBase64String(r.GetString(0)), Outside("access", r.GetString(1), r.GetGuid(2)))),
        new("outside_revoke_queue", "token_sealed", "select token_sealed, purpose, provider, user_id from outside_revoke_queue", r => (Convert.FromBase64String(r.GetString(0)), Outside(r.GetString(1), r.GetString(2), r.GetGuid(3)))),
        new("push_vapid", "private_sealed", "select private_sealed from push_vapid", r => (r.GetFieldValue<byte[]>(0), Vapid)),
        Bytea("push_subscriptions", "auth_sealed"),                 // the browser's authentication secret of one subscription (base 026, decision 449; the id of the row, PushStore.SealAuth)
        // the base's hub: the sign-in with a hub (a flow of ten minutes and the secret of the app) and the keys to the hub and the AI
        Text("hub_flows", "verifier"),
        Text("oidc_flows", "verifier"),                             // the PKCE verifier of an outside sign-in under way, ten minutes (base 009, OidcFlowStore; the id of the row)
        Text("hub_joins", "hint"),                                  // the ID token of a sign-in through the hub that waits for its next step, ten minutes (base 039, HubJoinStore; the id of the row)
        Setting("hub.secret", HubSecret),
        Setting("hub.app_key", HubAppKey),
        Setting("ai.app_key", AiAppKey),
    ];

    /// <summary>
    /// The <c>bytea</c> columns that are NOT sealed with the secret key, each with its reason (the test of the schema reads this list): a public key, a hash, a credential id that a browser sends in the clear, or a value wrapped with the recovery key.
    /// </summary>
    public static IReadOnlyDictionary<string, string> NotSealed { get; } = new Dictionary<string, string>
    {
        ["oidc_keys.public_key"] = "the public half of a signing key, published at the keys address",
        ["passkeys.credential_id"] = "the id of a credential, which the browser sends in the clear to find it",
        ["passkeys.public_key"] = "the public key of a passkey",
        ["passkey_challenges.hash"] = "the hash of a challenge (the key of the row), not a secret",
        ["push_vapid.public_key"] = "the public half of the push key pair, which goes to every browser",
        ["push_subscriptions.p256dh"] = "the public key of the browser's subscription (the base keeps it as the browser sent it)",
        ["push_subscriptions.auth"] = "the OLD plain column of the secret (base 026): the base seals every value into auth_sealed at its start and leaves this one null (the table's check allows only one of the two); the sealed one is in All",
        ["sign_in_steps.hash"] = "the SHA-256 of the 256 random bits in the cookie of a sign-in step (base 024), a hash, not a sealed value",
        ["remembered_devices.hash"] = "the SHA-256 of the token of a remembered device (base 025), a hash, not a sealed value",
        ["backup_recovery.wrapped"] = "the secret key WRAPPED with the recovery key (AES-256-GCM), worthless without the recovery key; it is not the secret key's own seal",
        ["files.sha256"] = "the SHA-256 of a stored file's content (base 023_files, FILE-01), a checksum, not a secret",
        ["file_links.token_hash"] = "the SHA-256 of a share link's token (base 023_files); the token itself is shown once and never stored",
        ["backup_recovery.pending_wrapped"] = "the same, of a recovery key that waits for its confirmation",
    };

    /// <summary>The result of opening every sealed value: how many there are and how many do not open, by column.</summary>
    public sealed record Report(int Total, int Unreadable, IReadOnlyDictionary<string, (int Total, int Unreadable)> Columns)
    {
        public bool Ok => Unreadable == 0;
    }

    /// <summary>Opens every sealed value of the schema of the connection with <paramref name="box"/> (on the connection and in the transaction given, so a restore sees its own uncommitted rows). Never throws for a value that does not open: it counts it.</summary>
    public static async Task<Report> CheckAsync(NpgsqlConnection conn, NpgsqlTransaction? tx, SecretBox box, CancellationToken ct)
    {
        int total = 0, bad = 0;
        var columns = new Dictionary<string, (int, int)>();
        foreach (var column in All)
        {
            int t = 0, b = 0;
            await using var cmd = new NpgsqlCommand(column.Sql, conn, tx);
            await using var r = await cmd.ExecuteReaderAsync(ct);
            while (await r.ReadAsync(ct))
            {
                (byte[] Sealed, Guid Owner)? value;
                try { value = column.Read(r); }
                catch (Exception e) when (e is FormatException or InvalidCastException) { t++; b++; continue; }
                if (value is not { } v) continue;
                t++;
                if (box.Decrypt(v.Sealed, v.Owner) is null) b++;
            }
            total += t;
            bad += b;
            columns[column.Name] = columns.TryGetValue(column.Name, out var old) ? (old.Item1 + t, old.Item2 + b) : (t, b);
        }
        return new Report(total, bad, columns);
    }
}
