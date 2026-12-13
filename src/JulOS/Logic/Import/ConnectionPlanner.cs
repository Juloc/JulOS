using System.Text.Json.Nodes;
using Base.Accounts;

namespace JulOS.Import;

/// <summary>One vault entry the import would write: for the Remote app, the person, the key <c>conn.&lt;id&gt;</c> and the JSON text (it holds the password: never print it).</summary>
public sealed record PlannedConnection(Guid UserId, string Key, string Json);

/// <summary>The plan of the connections import: what is written, and how many rows could not be opened with the old key.</summary>
public sealed record ConnectionPlan(IReadOnlyList<PlannedConnection> Entries, int FailedDecrypt);

/// <summary>
/// Pure rules of the connections import (no database): which login an old connection used (a copy of the old <c>LoginResolver.Choose</c> and of <c>ConnectionStore.ResolveLoginAsync</c>: its own login when it asks for it, else the login of its host for the
/// addresses the host password was set for, else its own) and the Remote app's entry (<c>ConnectionJson</c> version 1 of the Remote app, field for field). A row whose password cannot be opened with the old key is counted and not planned.
/// </summary>
public static class ConnectionPlanner
{
    /// <summary>The key of an entry in the vault, as the Remote app names it (<c>ConnectionJson.KeyOf</c>).</summary>
    public static string KeyOf(Guid id) => "conn." + id.ToString("D");

    /// <summary>The old kinds in the Remote app's words; <c>vnc</c> is the old kind of a later migration (015) that the same Remote kind covers.</summary>
    public static string? KindOf(string old) => old switch { "desktop" => "rdp", "screen" or "vnc" => "vnc", "terminal" => "ssh", _ => null };

    /// <param name="newHosts">The machines the NEW JulOS has: id to owner. A connection keeps its machine only when it is there and the same person's.</param>
    public static ConnectionPlan Make(OldConnections old, SecretBox oldKey, IReadOnlyDictionary<Guid, Guid> newHosts)
    {
        var logins = old.HostLogins.ToDictionary(h => h.HostId);
        var entries = new List<PlannedConnection>();
        var failed = 0;
        foreach (var c in old.Connections)
        {
            if (KindOf(c.Kind) is not { } kind) { failed++; continue; }
            logins.TryGetValue(c.HostId ?? Guid.Empty, out var host);
            if (host is not null && host.UserId != c.UserId) host = null;          // a host of another person is never used (the old store read it by owner)

            // LoginResolver.Choose
            var user = c.Username;
            var useHostSecret = false;
            bool stored;
            var ownPassword = c.Secret is not null;
            if (c.OwnLogin || host?.User is null) stored = ownPassword;
            else if (host.Secret is null)
            {
                var same = ownPassword && string.Equals(c.Username, host.User, StringComparison.Ordinal);
                user = host.User; stored = same;
            }
            else if (host.Targets.Contains(c.Host.Trim().ToLowerInvariant())) { user = host.User; stored = true; useHostSecret = true; }
            else stored = ownPassword;

            var password = "";
            if (stored)
            {
                var opened = useHostSecret ? oldKey.Decrypt(host!.Secret!, host.HostId) : oldKey.Decrypt(c.Secret!, c.Id);
                if (opened is null) { failed++; continue; }
                password = opened;
            }
            entries.Add(new PlannedConnection(c.UserId, KeyOf(c.Id), Json(c, kind, user, password, c.HostId is { } h && newHosts.TryGetValue(h, out var owner) && owner == c.UserId ? h : null)));
        }
        return new ConnectionPlan(entries, failed);
    }

    /// <summary>The Remote app's <c>ConnectionJson.Write</c>, version 1: the same names and types. Fields the old JulOS did not have: sound on, ask each time off, no key, no passphrase.</summary>
    private static string Json(OldConnection c, string kind, string user, string password, Guid? hostId) => new JsonObject
    {
        ["v"] = 1,
        ["name"] = c.Name, ["kind"] = kind, ["hostId"] = hostId?.ToString("D"), ["address"] = c.Host, ["port"] = c.Port, ["user"] = user,
        ["domain"] = c.Domain, ["notes"] = c.Notes, ["layout"] = c.KeyboardLayout, ["resolution"] = c.Resolution,
        ["driveShare"] = c.DriveShare, ["driveWrite"] = c.DriveWrite, ["sound"] = true, ["performance"] = c.Performance,
        ["ssh"] = new JsonObject { ["program"] = c.Program, ["workDir"] = c.WorkDir, ["keepAlive"] = c.KeepAlive, ["command"] = c.CustomCommand },
        ["askEachTime"] = false,
        ["secret"] = new JsonObject { ["password"] = password, ["privateKey"] = "", ["passphrase"] = "" },
        ["trust"] = new JsonObject { ["hostKey"] = c.HostKey, ["cert"] = c.CertFingerprint },
    }.ToJsonString();
}
