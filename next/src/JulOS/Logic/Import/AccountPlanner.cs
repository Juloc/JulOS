using System.Security.Cryptography;
using Base.Accounts;
using Base.Web.Settings;
using JulOS.Hosts;
using JulOS.Hub;
using JulOS.Links;

namespace JulOS.Import;

/// <summary>
/// The pure rules of the accounts import: which people are carried, who is the owner, the authenticator secret opened with the old key and sealed with the new one, which rows of
/// other tables follow their person, and which history line belongs to whom. It touches no database and writes nothing; a wrong key or a missing owner stops here (<see cref="ImportException"/>),
/// before the first row is written.
/// </summary>
public static class AccountPlanner
{
    /// <summary>The old JulOS stored an authenticator secret as <c>enc1:</c> and Base64 once it had a key (older values stayed plain text until its start migrated them).</summary>
    public const string SealedPrefix = "enc1:";

    public static AccountPlan Make(OldAccounts old, SecretBox oldKey, SecretBox newKey, SettingRules? rules = null)
    {
        // an account whose authenticator was never confirmed is the leftover of an unfinished setup: no person yet (the old sign-in centre listed only confirmed accounts too)
        var carried = old.People.Where(p => p.TotpConfirmed).ToList();
        var skipped = old.People.Where(p => !p.TotpConfirmed).ToList();
        if (carried.Count == 0) throw new ImportException("The old JulOS has no confirmed account: there is nobody to carry.");

        // the sign-in of the base looks a person up by the cleaned name (1 to 32 characters of a-z, 0-9, dot, dash, underscore; the old JulOS had the same rule): a name it would not find can never sign in
        if (carried.FirstOrDefault(p => PasswordPolicy.NormalizeUserName(p.Name) != p.Name) is { } odd)
            throw new ImportException($"The name '{odd.Name}' is not a name the sign-in accepts (lower case a-z, 0-9, dot, dash, underscore, at most 32). Rename that person in the old JulOS and make a new backup.");
        var (owner, how) = Owner(carried, old.PinnedOwner);
        var people = carried.Select(p => new PlannedPerson(
            p.Id, p.Name, p.PasswordHash, newKey.Encrypt(OpenTotp(p, oldKey), p.Id), p.TotpLastStep, p.CreatedAt, p.OidcSub, p.Id == owner ? ImportRoles.Owner : ImportRoles.Other)).ToList();

        var ids = carried.Select(p => p.Id).ToHashSet();
        var codes = old.RecoveryCodes.Where(c => ids.Contains(c.UserId)).ToList();
        var passkeys = old.Passkeys.Where(k => ids.Contains(k.UserId)).ToList();
        return new AccountPlan(people, skipped, codes, old.RecoveryCodes.Count - codes.Count, passkeys, old.Passkeys.Count - passkeys.Count, History(old.History, carried), how, Issuer(old.Issuer, ids, oldKey, newKey), Links(old.Links ?? OldLinks.Empty, old.Issuer.Apps.Select(a => a.Id).ToHashSet()), Hosts(old.Hosts ?? OldHosts.Empty, ids),
            rules is null ? null : SettingsPlanner.Make(old.Settings ?? OldSettings.Empty, ids, rules));
    }

    /// <summary>
    /// The sign-in centre (step 3b). The apps come as they are (the same client id and the same hash of the secret: an app keeps its settings), the roles of the people who are carried, the keys with the private part opened with the old key and sealed with the new one.
    /// The private key must open and must belong to its public part: a key that does not would sign tokens no app accepts, so the import stops before it writes anything. The address of the centre is carried only when it is valid (<see cref="IssuerRules.CheckIssuer"/>).
    /// </summary>
    private static IssuerPlan Issuer(OldIssuer old, HashSet<Guid> carried, SecretBox oldKey, SecretBox newKey)
    {
        var roles = old.Roles.Where(r => carried.Contains(r.UserId)).ToList();
        var keys = new List<PlannedIssuerKey>();
        foreach (var k in old.Keys)
        {
            if (k.Alg != IssuerTokens.Alg) throw new ImportException($"The signing key {k.Kid} uses {k.Alg}; the new JulOS signs with {IssuerTokens.Alg} only.");
            string? pkcs8 = null;
            byte[]? resealed = null;
            if (k.PrivateSealed is { } sealedKey)
            {
                pkcs8 = oldKey.Decrypt(sealedKey, k.Id) ?? throw new ImportException($"The signing key {k.Kid} of the sign-in centre cannot be opened with the old key. Is it the secret.key of the JulOS this backup came from?");
                using var ec = ECDsa.Create();
                try { ec.ImportPkcs8PrivateKey(Convert.FromBase64String(pkcs8), out _); }
                catch (Exception e) when (e is FormatException or CryptographicException) { throw new ImportException($"The signing key {k.Kid} is not a valid key."); }
                if (!ec.ExportSubjectPublicKeyInfo().AsSpan().SequenceEqual(k.PublicKey)) throw new ImportException($"The private part of the signing key {k.Kid} does not belong to its public part.");
                resealed = newKey.Encrypt(pkcs8, k.Id);
            }
            keys.Add(new PlannedIssuerKey(k.Id, k.Kid, k.Alg, k.PublicKey, resealed, k.CreatedAt, k.RetiredAt, pkcs8));
        }
        if (keys.Count(k => k.RetiredAt is null) > 1) throw new ImportException("The sign-in centre of the backup has more than one active signing key.");
        return new IssuerPlan(old.Apps, roles, old.Roles.Count - roles.Count, keys, IssuerRules.CheckIssuer(old.IssuerAddress).Issuer);
    }

    /// <summary>
    /// The app links (step 4, S5): a live link becomes a connected app of the base and its link row, with the id, the origin, the name, the generation, the sign-in client and the entry at the AI app it had. The rights are cut to what the new JulOS offers
    /// (<see cref="LinkRules.Cap"/>: the old <c>bindings</c> and <c>statements</c> have no way now). The KEY is not carried: the base accepts keys of its own form only (<c>cak_</c>), the old ones are of another form and cannot be written in it, so the app reconnects once
    /// (the sign-in of its people keeps working through the sign-in client that was carried). An ended link is not carried.
    /// </summary>
    private static LinkPlan Links(OldLinks old, HashSet<Guid> issuerApps)
    {
        var live = old.Links.Where(l => l.RevokedAt is null).Select(l =>
        {
            var scopes = LinkRules.Cap(l.Scopes);
            return new PlannedLink(l.Id, l.Origin, l.Name, l.OidcAppId is { } o && issuerApps.Contains(o) ? o : null, l.ReturnUri, scopes, [.. l.Scopes.Except(scopes).Order(StringComparer.Ordinal)], l.LinkedAt, l.Generation, l.AiRemoteId);
        }).ToList();
        return new LinkPlan(live, old.Links.Count - live.Count, old.UnlinkedKeys, old.NotifyChoices);
    }

    /// <summary>
    /// The machines (step 6a): the hosts of the people who are carried, each with the host name and system its agent reported, and the agents with the hash of their token as it is (an installed agent keeps its token, so it connects unchanged). A host or agent of a person who is not carried
    /// is left out (the person's rows go with them); an agent whose host is not carried too. A name the new table would refuse (1 to 60 characters; the old JulOS held the same rule) or more than 20 machines of one person stop the import before anything is written.
    /// </summary>
    private static HostPlan Hosts(OldHosts old, HashSet<Guid> carried)
    {
        var hosts = old.Hosts.Where(h => carried.Contains(h.UserId)).ToList();
        foreach (var h in hosts.Where(h => HostRules.CleanName(h.Name) != h.Name)) throw new ImportException($"The machine {h.Id} has a name the new JulOS does not accept (1 to 60 characters, no control characters). Rename it in the old JulOS and make a new backup.");
        if (hosts.GroupBy(h => h.UserId).FirstOrDefault(g => g.Count() > HostRules.MaxPerPerson) is { } many) throw new ImportException($"The person {many.Key} has {many.Count()} machines; the new JulOS allows {HostRules.MaxPerPerson}.");
        var ids = hosts.Select(h => h.Id).ToHashSet();
        var agents = old.Agents.Where(a => ids.Contains(a.HostId) && carried.Contains(a.UserId)).ToList();
        foreach (var a in agents.Where(a => !HostRules.Levels.Contains(a.Control))) throw new ImportException($"The agent of machine {a.HostId} has the level '{a.Control}', which the new JulOS does not know.");
        var byHost = agents.ToDictionary(a => a.HostId);
        var planned = hosts.Select(h => new PlannedHost(h.Id, h.UserId, h.Name, byHost.TryGetValue(h.Id, out var a) ? a.Hostname : null, byHost.TryGetValue(h.Id, out var b) ? b.Os : null, h.CreatedAt)).ToList();
        return new HostPlan(planned, agents, old.Hosts.Count - hosts.Count, old.Agents.Count - agents.Count, old.OpenCodes, old.Connections);
    }

    /// <summary>The owner as the old server would have named them: the pinned person; when it never pinned one, the oldest confirmed account (it pins that one at its first use). A pinned person who is gone gives no owner, and the new JulOS cannot start without an administrator: the import says so and stops.</summary>
    private static (Guid Owner, string How) Owner(IReadOnlyList<OldPerson> carried, Guid? pinned)
    {
        if (pinned is { } id)
            return carried.Any(p => p.Id == id)
                ? (id, "the pinned owner (instance setting oidc.owner)")
                : throw new ImportException("The instance setting oidc.owner names a person who is not a confirmed account of the backup. The new JulOS needs an administrator: pin an owner in the old JulOS and make a new backup.");
        var oldest = carried.OrderBy(p => p.CreatedAt).ThenBy(p => p.Id).First();
        return (oldest.Id, "the oldest confirmed account (the old JulOS had never pinned an owner)");
    }

    /// <summary>The secret in plain text. A value that cannot be opened (the wrong key, a damaged value) stops the whole import: a person would be carried who can never sign in.</summary>
    private static string OpenTotp(OldPerson person, SecretBox oldKey)
    {
        string? secret;
        if (!person.TotpStored.StartsWith(SealedPrefix, StringComparison.Ordinal)) secret = person.TotpStored;
        else
        {
            try { secret = oldKey.Decrypt(Convert.FromBase64String(person.TotpStored[SealedPrefix.Length..]), person.Id); }
            catch (FormatException) { secret = null; }
        }
        return string.IsNullOrEmpty(secret)
            ? throw new ImportException($"The authenticator secret of '{person.Name}' cannot be opened with the old key. Is it the secret.key of the JulOS this backup came from?")
            : secret;
    }

    /// <summary>
    /// The history line belongs to the person who has the name and existed when the line was written (decision 382: a line from before a person is a deleted namesake's, so it belongs to nobody).
    /// Lines of the old history are about security settings and approvals, not only sign-ins; they keep their event code and are carried as they are.
    /// </summary>
    private static List<PlannedHistoryLine> History(IReadOnlyList<OldHistoryLine> lines, IReadOnlyList<OldPerson> carried)
    {
        var byName = carried.ToDictionary(p => p.Name, StringComparer.OrdinalIgnoreCase);
        return [.. lines.OrderBy(l => l.Id).Select(l => new PlannedHistoryLine(l.At, l.UserName, l.Event, l.Detail,
            byName.TryGetValue(l.UserName, out var p) && l.At >= p.CreatedAt ? p.Id : null))];
    }
}
