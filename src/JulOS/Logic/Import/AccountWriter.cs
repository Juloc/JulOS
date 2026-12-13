using Base.Accounts;
using Base.Data;
using Npgsql;
using JulOS.Hub;

namespace JulOS.Import;

/// <summary>
/// Writes the plan of the accounts import into the new JulOS: the people with the ids of the old one, the sub the apps know them by, recovery codes, passkeys and the security history. It takes
/// the connection and the transaction of its caller and never opens or commits one (SVC-01): the caller commits only when this returns, so anything that is thrown here, a count that does not
/// match included, leaves the database as it was. Every statement names the person it is for (DATA-03).
/// </summary>
/// <param name="box">The secret box of the NEW key: used only to read back what was written and to compare, never to write.</param>
/// <param name="afterStep">Called with the name of each table after it was written; a test throws from it to prove that a failure in the middle leaves nothing behind.</param>
public sealed class AccountWriter(SecretBox box, Action<string>? afterStep = null)
{
    public async Task<ImportReport> WriteAsync(NpgsqlConnection conn, NpgsqlTransaction tx, OldAccounts old, AccountPlan plan, CancellationToken ct = default)
    {
        // the new JulOS is filled once, into a database that has no person yet: a second import would mix two JulOS
        var existing = (long)(await Scalar(conn, tx, "select count(*) from users", ct))!;
        if (existing > 0) throw new ImportException($"The new JulOS database already has {existing} account(s). The import fills an empty one (a new database, after the migrations ran).");
        var historyBefore = (long)(await Scalar(conn, tx, "select count(*) from account_audit", ct))!;

        foreach (var p in plan.People)
        {
            await conn.ExecAsync(tx,
                "insert into users (id, name, password_hash, totp_secret, totp_confirmed, totp_last_step, roles, state, created_at) values ($1, $2, $3, $4, true, $5, $6, 'active', $7)", ct,
                p.Id, p.Name, p.PasswordHash, Convert.ToBase64String(p.TotpSealed), p.TotpLastStep, new[] { p.Role }, p.CreatedAt);
            await conn.ExecAsync(tx, "insert into person_sub (user_id, sub) values ($1, $2)", ct, p.Id, p.Sub);
        }
        afterStep?.Invoke("users");
        foreach (var c in plan.RecoveryCodes) await conn.ExecAsync(tx, "insert into recovery_codes (user_id, code_hash) values ($1, $2)", ct, c.UserId, c.CodeHash);
        afterStep?.Invoke("recovery_codes");
        foreach (var k in plan.Passkeys)
            await conn.ExecAsync(tx,
                "insert into passkeys (id, user_id, credential_id, public_key, sign_count, name, aaguid, backup_eligible, backed_up, created_at, last_used_at) values ($1, $2, $3, $4, $5, $6, $7, $8, $9, $10, $11)", ct,
                k.Id, k.UserId, k.CredentialId, k.PublicKey, k.SignCount, k.Name, k.Aaguid, k.BackupEligible, k.BackedUp, k.CreatedAt, k.LastUsedAt);
        afterStep?.Invoke("passkeys");
        foreach (var l in plan.History)
            await conn.ExecAsync(tx, "insert into account_audit (at, user_name, event, detail, user_id) values ($1, $2, $3, $4, $5)", ct, l.At, l.UserName, l.Event, l.Detail, l.UserId);
        afterStep?.Invoke("account_audit");
        var issuerNotes = await new IssuerWriter(box).WriteAsync(conn, tx, plan.Issuer, ct);
        // the owner of the sign-in centre is the one administrator the import made: pinned, so a second administrator made later never takes the place by chance (decision 18)
        await conn.ExecAsync(tx, "insert into instance_settings (key, value) values ($1, to_jsonb($2::text)) on conflict (key) do update set value = excluded.value, updated_at = now()", ct,
            IssuerOwner.Key, plan.People.Single(p => p.Role == ImportRoles.Owner).Id.ToString());
        afterStep?.Invoke("oidc");
        var linkNotes = await LinkWriter.WriteAsync(conn, tx, plan.Links ?? new LinkPlan([], 0, 0, 0), ct);
        afterStep?.Invoke("app_links");
        var hostNotes = await HostWriter.WriteAsync(conn, tx, plan.Hosts ?? new HostPlan([], [], 0, 0, 0, 0), ct);
        afterStep?.Invoke("hosts");
        if (plan.Settings is { } settings) await SettingsWriter.WriteAsync(conn, tx, settings, ct);
        afterStep?.Invoke("settings");

        await VerifyAsync(conn, tx, plan, historyBefore, ct);
        return Report(old, plan, [.. issuerNotes, .. linkNotes, .. hostNotes]);
    }

    /// <summary>Reads back what was written and compares it with the plan: the counts per table, and for every person the id, the hash, the role, the sub and the secret that opens to the same value. Any difference throws.</summary>
    private async Task VerifyAsync(NpgsqlConnection conn, NpgsqlTransaction tx, AccountPlan plan, long historyBefore, CancellationToken ct)
    {
        Same("users", plan.People.Count, (long)(await Scalar(conn, tx, "select count(*) from users", ct))!);
        Same("person_sub", plan.People.Count, (long)(await Scalar(conn, tx, "select count(*) from person_sub", ct))!);
        Same("recovery_codes", plan.RecoveryCodes.Count, (long)(await Scalar(conn, tx, "select count(*) from recovery_codes", ct))!);
        Same("passkeys", plan.Passkeys.Count, (long)(await Scalar(conn, tx, "select count(*) from passkeys", ct))!);
        Same("account_audit", plan.History.Count, (long)(await Scalar(conn, tx, "select count(*) from account_audit", ct))! - historyBefore);
        Same("administrators", 1, (long)(await Scalar(conn, tx, "select count(*) from users where 'admin' = any(roles)", ct))!);

        var written = new Dictionary<Guid, (string Hash, string Secret, string[] Roles, string State, bool Confirmed, long Step, Guid Sub)>();
        await using (var cmd = conn.Cmd(tx, "select u.id, u.password_hash, u.totp_secret, u.roles, u.state, u.totp_confirmed, u.totp_last_step, s.sub from users u join person_sub s on s.user_id = u.id"))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) written[r.GetGuid(0)] = (r.GetString(1), r.GetString(2), r.GetFieldValue<string[]>(3), r.GetString(4), r.GetBoolean(5), r.GetInt64(6), r.GetGuid(7));
        foreach (var p in plan.People)
        {
            if (!written.TryGetValue(p.Id, out var w)) throw new ImportException($"The person {p.Id} was not written (or has no sub).");
            var planned = box.Decrypt(p.TotpSealed, p.Id);
            var back = box.Decrypt(Convert.FromBase64String(w.Secret), p.Id);
            if (planned is null || planned != back) throw new ImportException($"The authenticator secret of {p.Id} does not open to the same value after it was written.");
            if (w.Hash != p.PasswordHash || w.Sub != p.Sub || w.Step != p.TotpLastStep || !w.Confirmed || w.State != "active" || !w.Roles.SequenceEqual([p.Role]))
                throw new ImportException($"The person {p.Id} differs from the plan after it was written.");
        }

        var keys = new Dictionary<Guid, (byte[] Credential, byte[] PublicKey, long Count, Guid UserId)>();
        await using (var cmd = conn.Cmd(tx, "select id, credential_id, public_key, sign_count, user_id from passkeys"))
        await using (var r = await cmd.ExecuteReaderAsync(ct))
            while (await r.ReadAsync(ct)) keys[r.GetGuid(0)] = ((byte[])r[1], (byte[])r[2], r.GetInt64(3), r.GetGuid(4));
        foreach (var k in plan.Passkeys)
            if (!keys.TryGetValue(k.Id, out var w) || !w.Credential.AsSpan().SequenceEqual(k.CredentialId) || !w.PublicKey.AsSpan().SequenceEqual(k.PublicKey) || w.Count != k.SignCount || w.UserId != k.UserId)
                throw new ImportException($"The passkey {k.Id} differs from the plan after it was written.");
    }

    private static void Same(string what, long planned, long written)
    {
        if (planned != written) throw new ImportException($"{what}: {planned} planned, {written} in the new database after the write.");
    }

    /// <summary>The counts per table, old against new, and the notes about what was left out or does not fit. A line whose numbers do not add up (old is not new plus skipped) would have thrown before.</summary>
    private static ImportReport Report(OldAccounts old, AccountPlan plan, List<string> issuerNotes)
    {
        var counts = new List<ImportCount>
        {
            new("users", old.People.Count, plan.People.Count, plan.SkippedPeople.Count),
            new("person_sub (users.oidc_sub)", plan.People.Count, plan.People.Count, 0),
            new("recovery_codes", old.RecoveryCodes.Count, plan.RecoveryCodes.Count, plan.SkippedRecoveryCodes),
            new("passkeys", old.Passkeys.Count, plan.Passkeys.Count, plan.SkippedPasskeys),
            new("security_audit -> account_audit", old.History.Count, plan.History.Count, 0),
            new("oidc_apps", old.Issuer.Apps.Count, plan.Issuer.Apps.Count, 0),
            new("oidc_roles", old.Issuer.Roles.Count, plan.Issuer.Roles.Count, plan.Issuer.SkippedRoles),
            new("oidc_keys", old.Issuer.Keys.Count, plan.Issuer.Keys.Count, 0),
        };
        if (old.Links is { Links.Count: > 0 } && plan.Links is { } links) counts.Add(new("app_links -> connected_apps + app_links", old.Links.Links.Count, links.Links.Count, links.SkippedRevoked));
        if (old.Hosts is { Hosts.Count: > 0 } && plan.Hosts is { } hosts)
        {
            counts.Add(new("hosts", old.Hosts.Hosts.Count, hosts.Hosts.Count, hosts.SkippedHosts));
            counts.Add(new("agents", old.Hosts.Agents.Count, hosts.Agents.Count, hosts.SkippedAgents));
        }
        var notes = new List<string>
        {
            $"owner: {plan.OwnerHow}; roles: 1 admin, {plan.People.Count - 1} member",
            "sessions, open passkey challenges and the old step-up marks are not carried (everybody signs in once)",
            "the authenticator secrets were opened with the old key and sealed with the new one; recovery codes are hashes and came as they are",
        };
        if (plan.SkippedPeople.Count > 0)
            notes.Add($"{plan.SkippedPeople.Count} account(s) with an unconfirmed authenticator were left out (leftovers of an unfinished setup), with their {plan.SkippedRecoveryCodes} recovery code(s) and {plan.SkippedPasskeys} passkey(s)");
        var unowned = plan.History.Count(l => l.UserId is null);
        if (unowned > 0) notes.Add($"{unowned} history line(s) belong to nobody (a name that no carried person has, or a line from before that person existed): carried, with no person, as the base keeps such lines");
        notes.AddRange(issuerNotes);
        if (plan.Settings is { } settings) { counts.AddRange(SettingsWriter.Counts(settings)); notes.AddRange(SettingsWriter.Notes(settings)); }
        notes.Add("sign-in centre: the apps keep their client id and secret, the people their sub, and the signing keys are the old ones (the private part sealed with the new key); codes, access tokens, grants and the logout queue are flow state and are not carried (an app's open session ends, the person signs in once)");
        notes.Add(plan.Issuer.IssuerAddress is { } issuer
            ? $"sign-in centre: the address {issuer} (setting oidc.issuer) is carried; the apps know the centre by it, so it must stay the address of the new JulOS too"
            : "sign-in centre: the backup has no valid setting oidc.issuer (the old server may have had the address from its environment): set the setting oidc.issuer in the new JulOS to the address the apps know the centre by, or the centre stays off");
        notes.Add("passkeys work only while the setting site.address of the new JulOS is the address of the old one (AUTH-17)");
        var events = plan.History.GroupBy(l => l.Event).OrderBy(g => g.Key, StringComparer.Ordinal).Select(g => $"{g.Key} x{g.Count()}").ToList();
        return new ImportReport(counts, events, notes);
    }

    private static async Task<object?> Scalar(NpgsqlConnection conn, NpgsqlTransaction tx, string sql, CancellationToken ct)
    {
        await using var cmd = conn.Cmd(tx, sql);
        return await cmd.ExecuteScalarAsync(ct);
    }
}
