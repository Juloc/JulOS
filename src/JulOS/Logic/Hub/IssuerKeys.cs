using System.Security.Cryptography;
using Base.Accounts;
using Base.Data;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace JulOS.Hub;

/// <summary>The active signing key cannot be opened (a wrong key file, for example). Nothing is signed and nothing is deleted.</summary>
public sealed class IssuerKeysUnusableException() : InvalidOperationException("The active signing key cannot be opened with the key of this installation (a wrong secret.key?).");

/// <summary>A public key for the JWKS output (curve P-256, coordinates as Base64Url).</summary>
public sealed record IssuerPublicKey(string Kid, string X, string Y, DateTimeOffset CreatedAt, DateTimeOffset? RetiredAt);

/// <summary>
/// The signing keys of the sign-in centre (ES256, P-256; moved from the old <c>OidcKeys</c>). The first one is made when it is first needed; the private part lies in the database only sealed (<see cref="SecretBox"/>: the key of the installation is
/// not in the database, the id of the key's row is the associated data) and only for the active key. At a rotation the old key is "retired": its private part is deleted, its public part stays in the JWKS until its tokens have expired
/// (<see cref="Grace"/>) and in the database for <see cref="Keep"/> (for <c>id_token_hint</c>). This store owns its connections like the base's stores do (the keys are cached for 30 seconds), and its services are Execute services.
/// </summary>
public sealed class IssuerKeys(NpgsqlDataSource db, SecretBox box, TimeProvider clock, ILogger<IssuerKeys>? log = null)
{
    /// <summary>A retired key stays in the JWKS this long: the lifetime of the tokens plus the clocks' difference.</summary>
    public static readonly TimeSpan Grace = IssuerRules.TokenLifetime + TimeSpan.FromMinutes(5);

    /// <summary>It stays in the database this long for checking an <c>id_token_hint</c>.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromDays(30);

    private sealed record Row(Guid Id, string Kid, byte[] Public, byte[]? Sealed, DateTimeOffset CreatedAt, DateTimeOffset? RetiredAt);
    private sealed record Loaded(DateTimeOffset At, ECDsaSecurityKey? Active, IReadOnlyList<(Row Row, ECDsaSecurityKey Key)> All, bool ActiveUnusable);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Loaded? _cache;

    /// <summary>The last set of keys that was read (never emptied by a reset of the cache): the next reload takes over every key of it whose row did not change, so a reload makes no new key object in the normal case (HA-08).</summary>
    private Loaded? _last;

    /// <summary>The key objects the last reload did not take over (a retired or removed key). They are not disposed at once, since a call that got the old set may still sign with one; the next reload, 30 seconds later at the least, disposes them.</summary>
    private List<ECDsaSecurityKey> _dropped = [];
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(30);

    /// <summary>The active key is there but cannot be opened: the centre stands until the right key file is back or the administrator rotates on purpose.</summary>
    public async Task<bool> UnusableAsync(CancellationToken ct = default) => (await LoadAsync(ct)).ActiveUnusable;

    /// <summary>
    /// The key signed with now (made the first time). When the active key cannot be opened NOTHING happens silently: no replacement, no deleting (<see cref="IssuerKeysUnusableException"/>). With the right key file it works again without more;
    /// otherwise the administrator decides about "renew the key".
    /// </summary>
    public async Task<SecurityKey> ActiveAsync(CancellationToken ct = default)
    {
        var l = await LoadAsync(ct);
        if (l.Active is not null) return l.Active;
        if (l.ActiveUnusable) throw new IssuerKeysUnusableException();
        await _gate.WaitAsync(ct);
        try
        {
            _cache = null;
            if (await LoadCoreAsync(ct) is { Active: null, ActiveUnusable: false })
            {
                try { await InsertAsync(retireOld: false, ct); }
                catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { /* another start was faster */ }
            }
            _cache = null;
        }
        finally { _gate.Release(); }
        var after = await LoadAsync(ct);
        return after.Active ?? throw (after.ActiveUnusable ? new IssuerKeysUnusableException() : new InvalidOperationException("No signing key."));
    }

    /// <summary>The keys for the JWKS output: the active one and the retired ones, as long as their tokens may still be valid.</summary>
    public async Task<IReadOnlyList<IssuerPublicKey>> PublicKeysAsync(CancellationToken ct = default)
    {
        await ActiveAsync(ct);
        var now = clock.GetUtcNow();
        return [.. (await LoadAsync(ct)).All.Where(k => k.Row.RetiredAt is null || k.Row.RetiredAt + Grace > now).Select(k =>
        {
            var p = k.Key.ECDsa.ExportParameters(false);
            return new IssuerPublicKey(k.Row.Kid, IssuerRules.Base64Url(p.Q.X!), IssuerRules.Base64Url(p.Q.Y!), k.Row.CreatedAt, k.Row.RetiredAt);
        })];
    }

    /// <summary>Every stored key (the retired too), for checking an <c>id_token_hint</c>.</summary>
    public async Task<IReadOnlyList<SecurityKey>> ValidationKeysAsync(CancellationToken ct = default) =>
        [.. (await LoadAsync(ct)).All.Select(k => (SecurityKey)k.Key)];

    /// <summary>A new key becomes the active one; the old one stays <see cref="Grace"/> long in the JWKS. Gives the id of the new key.</summary>
    public async Task<string> RotateAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try { var kid = await InsertAsync(retireOld: true, ct); _cache = null; return kid; }
        finally { _gate.Release(); }
    }

    /// <summary>Removes keys that are retired longer than <see cref="Keep"/>. Gives the count.</summary>
    public async Task<int> PurgeAsync(CancellationToken ct = default)
    {
        await using var cmd = db.Cmd("delete from oidc_keys where retired_at is not null and retired_at < $1", clock.GetUtcNow() - Keep);
        var n = await cmd.ExecuteNonQueryAsync(ct);
        if (n > 0) _cache = null;
        return n;
    }

    // ---- inside ----

    private async Task<Loaded> LoadAsync(CancellationToken ct)
    {
        if (_cache is { } c && clock.GetUtcNow() - c.At < CacheFor) return c;
        await _gate.WaitAsync(ct);
        try { return _cache is { } c2 && clock.GetUtcNow() - c2.At < CacheFor ? c2 : _cache = await LoadCoreAsync(ct); }
        finally { _gate.Release(); }
    }

    private async Task<Loaded> LoadCoreAsync(CancellationToken ct)
    {
        var rows = new List<Row>();
        await using (var cmd = db.Cmd("select id, kid, public_key, private_sealed, created_at, retired_at from oidc_keys order by created_at desc"))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                rows.Add(new Row(r.GetGuid(0), r.GetString(1), r.GetFieldValue<byte[]>(2), r.IsDBNull(3) ? null : r.GetFieldValue<byte[]>(3), r.GetFieldValue<DateTimeOffset>(4), r.IsDBNull(5) ? null : r.GetFieldValue<DateTimeOffset>(5)));

        var all = new List<(Row, ECDsaSecurityKey)>();
        ECDsaSecurityKey? active = null;
        var unusable = false;
        var before = _last;
        foreach (var row in rows)
        {
            if (before is not null && Same(before, row) is { } kept)
            {
                all.Add((row, kept));
                if (row.RetiredAt is null && row.Sealed is not null) active = kept;
                continue;
            }
            var ec = ECDsa.Create();
            if (row.RetiredAt is null && row.Sealed is not null)
            {
                // the active key, with its private part (when it cannot be opened the key of this installation is another one: then there is no active key here)
                if (box.Decrypt(row.Sealed, row.Id) is not { } pkcs8)
                {
                    unusable = true;
                    ec.ImportSubjectPublicKeyInfo(row.Public, out _);                       // the public part stays visible, but nothing is ever signed with it
                    all.Add((row, new ECDsaSecurityKey(ec) { KeyId = row.Kid }));
                    log?.LogError("The active signing key {Kid} cannot be opened (a wrong secret.key?). The sign-in centre is off; nothing is deleted. It goes on with the right key.", row.Kid);
                    continue;
                }
                ec.ImportPkcs8PrivateKey(Convert.FromBase64String(pkcs8), out _);
                var key = new ECDsaSecurityKey(ec) { KeyId = row.Kid };
                active = key; all.Add((row, key));
            }
            else
            {
                ec.ImportSubjectPublicKeyInfo(row.Public, out _);
                all.Add((row, new ECDsaSecurityKey(ec) { KeyId = row.Kid }));
            }
        }
        var loaded = new Loaded(clock.GetUtcNow(), active, all, unusable);
        // what the reload before dropped is out of every hand by now (the cache lives 30 seconds, a call a few milliseconds): dispose it; what this reload drops waits for the next one
        foreach (var old in _dropped) old.ECDsa.Dispose();
        _dropped = before is null ? [] : [.. before.All.Select(k => k.Key).Where(k => !all.Any(n => ReferenceEquals(n.Item2, k)))];
        _last = loaded;
        return loaded;
    }

    /// <summary>The key object of the last set for a row that has not changed (same row, same public and sealed bytes, same retirement), or null. The active key counts only when it was opened then.</summary>
    private static ECDsaSecurityKey? Same(Loaded before, Row row)
    {
        foreach (var (old, key) in before.All)
        {
            if (old.Id != row.Id || old.Kid != row.Kid || old.RetiredAt != row.RetiredAt || old.CreatedAt != row.CreatedAt) continue;
            if (!old.Public.AsSpan().SequenceEqual(row.Public)) return null;
            if ((old.Sealed is null) != (row.Sealed is null) || (old.Sealed is not null && !old.Sealed.AsSpan().SequenceEqual(row.Sealed)) ) return null;
            if (row.RetiredAt is null && row.Sealed is not null && !ReferenceEquals(before.Active, key)) return null;          // the active key that could not be opened is tried again
            return key;
        }
        return null;
    }

    private async Task<string> InsertAsync(bool retireOld, CancellationToken ct)
    {
        var id = Guid.NewGuid();
        using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
        var kid = IssuerRules.Base64Url(RandomNumberGenerator.GetBytes(9));
        var pkcs8 = Convert.ToBase64String(ec.ExportPkcs8PrivateKey());
        var sealedKey = box.Encrypt(pkcs8, id);
        await db.InTransactionAsync(async (conn, tx) =>
        {
            // the old key can sign no more: its private part is deleted
            if (retireOld) await conn.ExecAsync(tx, "update oidc_keys set retired_at = $1, private_sealed = null where retired_at is null", ct, clock.GetUtcNow());
            await conn.ExecAsync(tx, "insert into oidc_keys (id, kid, alg, public_key, private_sealed, created_at) values ($1, $2, $3, $4, $5, $6)", ct,
                id, kid, IssuerTokens.Alg, ec.ExportSubjectPublicKeyInfo(), sealedKey, clock.GetUtcNow());
        }, ct);
        return kid;
    }
}
