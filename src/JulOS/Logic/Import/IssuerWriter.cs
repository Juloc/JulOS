using Base.Accounts;
using Base.Data;
using JulOS.Hub;
using Npgsql;

namespace JulOS.Import;

/// <summary>
/// Writes the sign-in centre part of the import (step 3b): the apps, the roles, the signing keys and the address of the centre. Like <see cref="AccountWriter"/> it takes the connection and the transaction of its caller and never opens or commits one, so a failure
/// anywhere leaves the database as it was. The apps keep their id, client id and the hash of their secret; a key keeps its row id and kid and its private part is sealed with the NEW key (the row's id is the associated data, as before). After the write every row is read back
/// and compared, and a signing key that was carried is opened again with the new key and must still match its public part.
/// </summary>
public sealed class IssuerWriter(SecretBox box)
{
    /// <summary>Gives the notes about what was written or left alone.</summary>
    public async Task<List<string>> WriteAsync(NpgsqlConnection conn, NpgsqlTransaction tx, IssuerPlan plan, CancellationToken ct)
    {
        var notes = new List<string>();
        var apps = (long)(await Scalar(conn, tx, "select count(*) from oidc_apps", ct))!;
        if (apps > 0) throw new ImportException($"The new JulOS database already has {apps} app(s) of the sign-in centre. The import fills an empty one.");
        // The centre makes its first key the first time anybody asks for the keys, even before there is a person: such a key signed nothing for any app (there is none), so the keys of the old centre replace it.
        var own = (long)(await Scalar(conn, tx, "select count(*) from oidc_keys", ct))!;
        if (own > 0 && plan.Keys.Count > 0)
        {
            await conn.ExecAsync(tx, "delete from oidc_keys", ct);
            notes.Add($"{own} signing key(s) the new JulOS had made by itself (nobody used them) were replaced by the old ones");
        }

        foreach (var a in plan.Apps)
            await conn.ExecAsync(tx,
                "insert into oidc_apps (id, name, client_id, secret_hash, redirect_uris, post_logout_uris, backchannel_uri, roles, enabled, created_at, secret_changed_at, backchannel_private) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11, $12)", ct,
                a.Id, a.Name, a.ClientId, a.SecretHash, a.RedirectUris, a.PostLogoutUris, a.BackchannelUri, a.Roles, a.Enabled, a.CreatedAt, a.SecretChangedAt, a.BackchannelPrivate);
        foreach (var r in plan.Roles) await conn.ExecAsync(tx, "insert into oidc_roles (app_id, user_id, role) values ($1, $2, $3)", ct, r.AppId, r.UserId, r.Role);
        foreach (var k in plan.Keys)
            await conn.ExecAsync(tx, "insert into oidc_keys (id, kid, alg, public_key, private_sealed, created_at, retired_at) values ($1, $2, $3, $4, $5, $6, $7)", ct, k.Id, k.Kid, k.Alg, k.PublicKey, k.PrivateSealed, k.CreatedAt, k.RetiredAt);
        if (plan.IssuerAddress is { } address)
            await conn.ExecAsync(tx, "insert into instance_settings (key, value) values ($1, to_jsonb($2::text)) on conflict (key) do update set value = excluded.value, updated_at = now()", ct, IssuerSettings.Key, address);

        await VerifyAsync(conn, tx, plan, ct);
        return notes;
    }

    private async Task VerifyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, IssuerPlan plan, CancellationToken ct)
    {
        Same("oidc_apps", plan.Apps.Count, (long)(await Scalar(conn, tx, "select count(*) from oidc_apps", ct))!);
        Same("oidc_roles", plan.Roles.Count, (long)(await Scalar(conn, tx, "select count(*) from oidc_roles", ct))!);
        Same("oidc_keys", plan.Keys.Count, (long)(await Scalar(conn, tx, "select count(*) from oidc_keys", ct))!);

        var apps = new Dictionary<Guid, OldIssuerApp>();
        await using (var cmd = conn.Cmd(tx, "select id, name, client_id, secret_hash, redirect_uris, post_logout_uris, backchannel_uri, roles, enabled, created_at, secret_changed_at, backchannel_private from oidc_apps"))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct))
                apps[r.GetGuid(0)] = new OldIssuerApp(r.GetGuid(0), r.GetString(1), r.GetString(2), r.GetString(3), r.GetFieldValue<string[]>(4), r.GetFieldValue<string[]>(5), r.TextOrNull(6), r.GetFieldValue<string[]>(7), r.GetBoolean(8), r.Time(9), r.Time(10), r.GetBoolean(11));
        foreach (var a in plan.Apps)
            if (!apps.TryGetValue(a.Id, out var w) || w.Name != a.Name || w.ClientId != a.ClientId || w.SecretHash != a.SecretHash || !w.RedirectUris.SequenceEqual(a.RedirectUris) || !w.PostLogoutUris.SequenceEqual(a.PostLogoutUris)
                || w.BackchannelUri != a.BackchannelUri || !w.Roles.SequenceEqual(a.Roles) || w.Enabled != a.Enabled || w.BackchannelPrivate != a.BackchannelPrivate || w.CreatedAt != a.CreatedAt || w.SecretChangedAt != a.SecretChangedAt)
                throw new ImportException($"The app {a.Id} differs from the plan after it was written.");

        var roles = new HashSet<(Guid, Guid, string)>();
        await using (var cmd = conn.Cmd(tx, "select app_id, user_id, role from oidc_roles"))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) roles.Add((r.GetGuid(0), r.GetGuid(1), r.GetString(2)));
        foreach (var role in plan.Roles)
            if (!roles.Contains((role.AppId, role.UserId, role.Role))) throw new ImportException($"The role of {role.UserId} in {role.AppId} differs from the plan after it was written.");

        foreach (var k in plan.Keys)
        {
            byte[]? publicKey; byte[]? sealedKey; string? kid;
            await using (var cmd = conn.Cmd(tx, "select kid, public_key, private_sealed from oidc_keys where id = $1", k.Id))
            await using (var r = await cmd.ExecuteReaderAsync(ct))
            {
                if (!await r.ReadAsync(ct)) throw new ImportException($"The signing key {k.Id} was not written.");
                kid = r.GetString(0); publicKey = (byte[])r[1]; sealedKey = r.IsDBNull(2) ? null : (byte[])r[2];
            }
            if (kid != k.Kid || !publicKey.AsSpan().SequenceEqual(k.PublicKey)) throw new ImportException($"The signing key {k.Kid} differs from the plan after it was written.");
            if (k.PrivatePkcs8 is not null && (sealedKey is null || box.Decrypt(sealedKey, k.Id) != k.PrivatePkcs8))
                throw new ImportException($"The private part of the signing key {k.Kid} does not open to the same value with the new key after it was written.");
        }
        if (plan.IssuerAddress is { } address
            && await Scalar(conn, tx, "select value #>> '{}' from instance_settings where key = $1", ct, IssuerSettings.Key) as string != address)
            throw new ImportException("The address of the sign-in centre differs from the plan after it was written.");
    }

    private static void Same(string what, long planned, long written)
    {
        if (planned != written) throw new ImportException($"{what}: {planned} planned, {written} in the new database after the write.");
    }

    private static async Task<object?> Scalar(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct, params object?[] args)
    {
        await using var cmd = conn.Cmd(tx, sql, args);
        var value = await cmd.ExecuteScalarAsync(ct);
        return value is DBNull ? null : value;
    }
}
