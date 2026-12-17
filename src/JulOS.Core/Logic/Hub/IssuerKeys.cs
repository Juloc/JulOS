using System.Security.Cryptography;
using Base.Accounts;
using Base.Data;
using Microsoft.IdentityModel.Tokens;
using Npgsql;

namespace JulOS.Hub;

/// <summary>The active signing key cannot be opened (a wrong key file, for example). Nothing is signed and nothing is deleted.</summary>
public sealed class IssuerKeysUnusableException() : InvalidOperationException("The active signing key cannot be opened with the key of this installation (a wrong secret.key?).");

/// <summary>A public key for the JWKS output: an EC key (curve P-256, <see cref="X"/> and <see cref="Y"/>) or an RSA key (<see cref="N"/> and <see cref="E"/>), all Base64Url.</summary>
public sealed record IssuerPublicKey(string Kid, string Alg, string? X, string? Y, string? N, string? E, DateTimeOffset CreatedAt, DateTimeOffset? RetiredAt);

/// <summary>
/// The signing keys of the sign-in centre (ES256, P-256, moved from the old <c>OidcKeys</c>; and RS256, RSA 2048, for the clients that ask for it, decision 124). The first one is made when it is first needed (the RSA key when the first RS256 client needs it); the private part lies in the database only sealed (<see cref="SecretBox"/>: the key of the installation is
/// not in the database, the id of the key's row is the associated data) and only for the active key. At a rotation the old key is "retired": its private part is deleted, its public part stays in the JWKS until its tokens have expired
/// (<see cref="Grace"/>) and in the database for <see cref="Keep"/> (for <c>id_token_hint</c>). There is one active key per algorithm. Both kinds come from .NET's own classes (<see cref="ECDsa"/>, <see cref="RSA"/>, C-13). This store owns its connections like the base's stores do (the keys are cached for 30 seconds), and its services are Execute services.
/// </summary>
public sealed class IssuerKeys(NpgsqlDataSource db, SecretBox box, TimeProvider clock, ILogger<IssuerKeys>? log = null)
{
    /// <summary>A retired key stays in the JWKS this long: the lifetime of the tokens plus the clocks' difference.</summary>
    public static readonly TimeSpan Grace = IssuerRules.TokenLifetime + TimeSpan.FromMinutes(5);

    /// <summary>It stays in the database this long for checking an <c>id_token_hint</c>.</summary>
    public static readonly TimeSpan Keep = TimeSpan.FromDays(30);

    private sealed record Row(Guid Id, string Kid, string Alg, byte[] Public, byte[]? Sealed, DateTimeOffset CreatedAt, DateTimeOffset? RetiredAt);
    private sealed record Loaded(DateTimeOffset At, IReadOnlyDictionary<string, SecurityKey> Actives, IReadOnlyList<(Row Row, SecurityKey Key)> All, bool ActiveUnusable);

    private readonly SemaphoreSlim _gate = new(1, 1);
    private volatile Loaded? _cache;

    /// <summary>The last set of keys that was read (never emptied by a reset of the cache): the next reload takes over every key of it whose row did not change, so a reload makes no new key object in the normal case (HA-08).</summary>
    private Loaded? _last;

    /// <summary>The key objects the last reload did not take over (a retired or removed key). They are not disposed at once, since a call that got the old set may still sign with one; the next reload, 30 seconds later at the least, disposes them.</summary>
    private List<SecurityKey> _dropped = [];
    private static readonly TimeSpan CacheFor = TimeSpan.FromSeconds(30);

    /// <summary>The active key is there but cannot be opened: the centre stands until the right key file is back or the administrator rotates on purpose.</summary>
    public async Task<bool> UnusableAsync(CancellationToken ct = default) => (await LoadAsync(ct)).ActiveUnusable;

    /// <summary>
    /// The key signed with now for an algorithm (ES256 or RS256; made the first time). When the active key cannot be opened NOTHING happens silently: no replacement, no deleting (<see cref="IssuerKeysUnusableException"/>). With the right key file it works again without more;
    /// otherwise the administrator decides about "renew the key".
    /// </summary>
    public async Task<SecurityKey> ActiveAsync(string alg = IssuerTokens.Alg, CancellationToken ct = default)
    {
        if (alg is not (IssuerTokens.Alg or IssuerTokens.RsAlg)) throw new ArgumentException("Unknown algorithm: " + alg, nameof(alg));
        var l = await LoadAsync(ct);
        if (l.Actives.TryGetValue(alg, out var key)) return key;
        if (l.ActiveUnusable) throw new IssuerKeysUnusableException();
        await _gate.WaitAsync(ct);
        try
        {
            _cache = null;
            if (await LoadCoreAsync(ct) is { ActiveUnusable: false } now && !now.Actives.ContainsKey(alg))
            {
                try { await InsertAsync([alg], retireOld: false, ct); }
                catch (PostgresException e) when (e.SqlState == PostgresErrorCodes.UniqueViolation) { /* another start was faster */ }
            }
            _cache = null;
        }
        finally { _gate.Release(); }
        var after = await LoadAsync(ct);
        return after.Actives.TryGetValue(alg, out var made) ? made : throw (after.ActiveUnusable ? new IssuerKeysUnusableException() : new InvalidOperationException("No signing key."));
    }

    /// <summary>The algorithm of a client's tokens (<c>oidc_apps.id_token_signed_response_alg</c>): the key it signs with now.</summary>
    public Task<SecurityKey> ActiveAsync(CancellationToken ct) => ActiveAsync(IssuerTokens.Alg, ct);

    /// <summary>Whether a client asks for RS256: then the RSA key is made and published, else nobody has it (an install without such a client keeps exactly its one EC key).</summary>
    private Task<bool> RsaWantedAsync(CancellationToken ct) =>
        db.ScalarAsync<bool>("select exists (select 1 from oidc_apps where id_token_signed_response_alg = 'RS256') or exists (select 1 from oidc_keys where alg = 'RS256' and retired_at is null)", ct);

    /// <summary>The algorithms the centre signs with now, for the discovery document: ES256 always, RS256 when a client uses it.</summary>
    public async Task<string[]> AlgorithmsAsync(CancellationToken ct = default) => await RsaWantedAsync(ct) ? [IssuerTokens.Alg, IssuerTokens.RsAlg] : [IssuerTokens.Alg];

    /// <summary>The keys for the JWKS output: the active one and the retired ones, as long as their tokens may still be valid.</summary>
    public async Task<IReadOnlyList<IssuerPublicKey>> PublicKeysAsync(CancellationToken ct = default)
    {
        await ActiveAsync(IssuerTokens.Alg, ct);
        if (await RsaWantedAsync(ct)) await ActiveAsync(IssuerTokens.RsAlg, ct);
        var now = clock.GetUtcNow();
        return [.. (await LoadAsync(ct)).All.Where(k => k.Row.RetiredAt is null || k.Row.RetiredAt + Grace > now).Select(k => Public(k.Row, k.Key))];
    }

    private static IssuerPublicKey Public(Row row, SecurityKey key)
    {
        if (key is RsaSecurityKey rsa)
        {
            var p = rsa.Rsa.ExportParameters(false);
            return new IssuerPublicKey(row.Kid, row.Alg, null, null, IssuerRules.Base64Url(p.Modulus!), IssuerRules.Base64Url(p.Exponent!), row.CreatedAt, row.RetiredAt);
        }
        var q = ((ECDsaSecurityKey)key).ECDsa.ExportParameters(false);
        return new IssuerPublicKey(row.Kid, row.Alg, IssuerRules.Base64Url(q.Q.X!), IssuerRules.Base64Url(q.Q.Y!), null, null, row.CreatedAt, row.RetiredAt);
    }

    /// <summary>Every stored key (the retired too), for checking an <c>id_token_hint</c>.</summary>
    public async Task<IReadOnlyList<SecurityKey>> ValidationKeysAsync(CancellationToken ct = default) =>
        [.. (await LoadAsync(ct)).All.Select(k => (SecurityKey)k.Key)];

    /// <summary>A new key becomes the active one, for every algorithm that has an active key (and always ES256); the old ones stay <see cref="Grace"/> long in the JWKS. Gives the id of the new ES256 key.</summary>
    public async Task<string> RotateAsync(CancellationToken ct = default)
    {
        await _gate.WaitAsync(ct);
        try
        {
            var algs = (await db.QueryAsync("select distinct alg from oidc_keys where retired_at is null", r => r.GetString(0), ct)).Append(IssuerTokens.Alg).Distinct().ToArray();
            var kids = await InsertAsync(algs, retireOld: true, ct);
            _cache = null;
            return kids[IssuerTokens.Alg];
        }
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
        await using (var cmd = db.Cmd("select id, kid, alg, public_key, private_sealed, created_at, retired_at from oidc_keys order by created_at desc"))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                rows.Add(new Row(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetFieldValue<byte[]>(3), r.IsDBNull(4) ? null : r.GetFieldValue<byte[]>(4), r.GetFieldValue<DateTimeOffset>(5), r.IsDBNull(6) ? null : r.GetFieldValue<DateTimeOffset>(6)));

        var all = new List<(Row, SecurityKey)>();
        var actives = new Dictionary<string, SecurityKey>();
        var unusable = false;
        var before = _last;
        foreach (var row in rows)
        {
            if (before is not null && Same(before, row) is { } kept)
            {
                all.Add((row, kept));
                if (row.RetiredAt is null && row.Sealed is not null) actives[row.Alg] = kept;
                continue;
            }
            if (row.RetiredAt is null && row.Sealed is not null)
            {
                // an active key, with its private part (when it cannot be opened the key of this installation is another one: then there is no active key here)
                if (box.Decrypt(row.Sealed, row.Id) is not { } pkcs8)
                {
                    unusable = true;
                    all.Add((row, Build(row, null)));                                         // the public part stays visible, but nothing is ever signed with it
                    log?.LogError("The active signing key {Kid} cannot be opened (a wrong secret.key?). The sign-in centre is off; nothing is deleted. It goes on with the right key.", row.Kid);
                    continue;
                }
                if (Read(row, Convert.FromBase64String(pkcs8)) is not { } key) { unusable = true; continue; }
                actives[row.Alg] = key; all.Add((row, key));
            }
            else if (Read(row, null) is { } key) all.Add((row, key));
        }
        var loaded = new Loaded(clock.GetUtcNow(), actives, all, unusable);
        // what the reload before dropped is out of every hand by now (the cache lives 30 seconds, a call a few milliseconds): dispose it; what this reload drops waits for the next one
        foreach (var old in _dropped) Dispose(old);
        _dropped = before is null ? [] : [.. before.All.Select(k => k.Key).Where(k => !all.Any(n => ReferenceEquals(n.Item2, k)))];
        _last = loaded;
        return loaded;
    }

    /// <summary>
    /// The key object of a row, or null when its bytes are not a key (a row written by hand or broken): that row alone is left out and logged, so one bad row never takes the whole key set, and with it every sign-in
    /// and the JWKS, down. An active key that cannot be read counts as unusable, as one that cannot be opened.
    /// </summary>
    private SecurityKey? Read(Row row, byte[]? pkcs8)
    {
        try { return Build(row, pkcs8); }
        catch (CryptographicException)
        {
            log?.LogError("The signing key {Kid} is not a readable key; it is left out. Nothing is deleted.", row.Kid);
            return null;
        }
    }

    /// <summary>The key object of a row: with its private part (<paramref name="pkcs8"/>) or the public part only.</summary>
    private static SecurityKey Build(Row row, byte[]? pkcs8)
    {
        if (row.Alg == IssuerTokens.RsAlg)
        {
            var rsa = RSA.Create();
            if (pkcs8 is not null) rsa.ImportPkcs8PrivateKey(pkcs8, out _); else rsa.ImportSubjectPublicKeyInfo(row.Public, out _);
            return new RsaSecurityKey(rsa) { KeyId = row.Kid };
        }
        var ec = ECDsa.Create();
        if (pkcs8 is not null) ec.ImportPkcs8PrivateKey(pkcs8, out _); else ec.ImportSubjectPublicKeyInfo(row.Public, out _);
        return new ECDsaSecurityKey(ec) { KeyId = row.Kid };
    }

    private static void Dispose(SecurityKey key)
    {
        if (key is ECDsaSecurityKey ec) ec.ECDsa.Dispose();
        else if (key is RsaSecurityKey rsa) rsa.Rsa?.Dispose();
    }

    /// <summary>The key object of the last set for a row that has not changed (same row, same public and sealed bytes, same retirement), or null. An active key counts only when it was opened then.</summary>
    private static SecurityKey? Same(Loaded before, Row row)
    {
        foreach (var (old, key) in before.All)
        {
            if (old.Id != row.Id || old.Kid != row.Kid || old.Alg != row.Alg || old.RetiredAt != row.RetiredAt || old.CreatedAt != row.CreatedAt) continue;
            if (!old.Public.AsSpan().SequenceEqual(row.Public)) return null;
            if ((old.Sealed is null) != (row.Sealed is null) || (old.Sealed is not null && !old.Sealed.AsSpan().SequenceEqual(row.Sealed)) ) return null;
            if (row.RetiredAt is null && row.Sealed is not null && !(before.Actives.TryGetValue(row.Alg, out var was) && ReferenceEquals(was, key))) return null;          // an active key that could not be opened is tried again
            return key;
        }
        return null;
    }

    /// <summary>Makes a new active key for each algorithm and, with <paramref name="retireOld"/>, retires the old ones, in one transaction. Gives the id of each new key by algorithm.</summary>
    private async Task<Dictionary<string, string>> InsertAsync(string[] algs, bool retireOld, CancellationToken ct)
    {
        var made = new List<(Guid Id, string Kid, string Alg, byte[] Public, byte[] Sealed)>();
        foreach (var alg in algs)
        {
            var id = Guid.NewGuid();
            var kid = IssuerRules.Base64Url(RandomNumberGenerator.GetBytes(9));
            if (alg == IssuerTokens.RsAlg)
            {
                using var rsa = RSA.Create(2048);
                made.Add((id, kid, alg, rsa.ExportSubjectPublicKeyInfo(), box.Encrypt(Convert.ToBase64String(rsa.ExportPkcs8PrivateKey()), id)));
            }
            else
            {
                using var ec = ECDsa.Create(ECCurve.NamedCurves.nistP256);
                made.Add((id, kid, alg, ec.ExportSubjectPublicKeyInfo(), box.Encrypt(Convert.ToBase64String(ec.ExportPkcs8PrivateKey()), id)));
            }
        }
        await db.InTransactionAsync(async (conn, tx) =>
        {
            foreach (var k in made)
            {
                // the old key can sign no more: its private part is deleted
                if (retireOld) await conn.ExecAsync(tx, "update oidc_keys set retired_at = $1, private_sealed = null where retired_at is null and alg = $2", ct, clock.GetUtcNow(), k.Alg);
                await conn.ExecAsync(tx, "insert into oidc_keys (id, kid, alg, public_key, private_sealed, created_at) values ($1, $2, $3, $4, $5, $6)", ct, k.Id, k.Kid, k.Alg, k.Public, k.Sealed, clock.GetUtcNow());
            }
        }, ct);
        return made.ToDictionary(k => k.Alg, k => k.Kid);
    }
}
