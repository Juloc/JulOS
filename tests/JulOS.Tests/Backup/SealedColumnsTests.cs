using System.Text.RegularExpressions;
using Base.Accounts;
using Base.Data;
using Base.Web;
using JulOS.Backup;
using JulOS.Tests.Import;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Backup;

/// <summary>
/// The one list of sealed places (<see cref="SealedColumns"/>) against the real world: every place is filled through the real store that seals it (so the owner each derivation names is the one the base uses, a wrong derivation would make a restore refuse a good key),
/// and the schema is walked so a new column that holds a secret cannot be forgotten (step 9a).
/// </summary>
public class SealedColumnsTests
{
    [Fact]
    public async Task Every_sealed_place_is_filled_through_the_real_stores_and_opens_with_the_key()
    {
        await using var h = await BackupHost.StartAsync();
        var s = h.Host.Kit.App.Services;
        var data = h.Data;
        var user = OldInstall.OwnerId;
        var session = await h.Host.SessionOfAsync(user);
        var sessionId = await data.ScalarAsync<Guid>("select id from sessions where user_id = $1 limit 1", CancellationToken.None, user);
        var now = DateTimeOffset.UtcNow;

        await s.GetRequiredService<PushStore>().VapidAsync();
        await s.GetRequiredService<PushStore>().SubscribeAsync(user, "https://push.example.com/endpoint-1", Enumerable.Repeat((byte)1, 65).ToArray(), Enumerable.Repeat((byte)2, 16).ToArray(), "a device");
        var outside = s.GetRequiredService<OutsideStore>();
        await outside.SetClientAsync("google", "client-id", "client-secret");
        await outside.SaveFlowAsync("google", "state-hash-1", user, "session-hash", "a-verifier", "https://example.com/cb");
        Assert.True(await outside.SetFlowCodeAsync("google", "state-hash-1", "a-code"));
        var tx = await SqlTx.BeginAsync(data, CancellationToken.None);
        await outside.SaveAsync(tx, user, "google", "label", "refresh-token", "access-token", now.AddHours(1), "scope");
        await JulOS.Google.GoogleStore.InsertAsync(tx, BackupHost.Box, "google-client-id", "google-client-secret", ["https://a.example.com/outside/google/callback"], now, CancellationToken.None);
        var connections = s.GetRequiredService<AppConnectionStore>();
        await connections.AddAskAsync(tx, user, sessionId, "ask-state-hash", "ask-verifier", "granter", "app", ["vault"], "https://example.com/back", CancellationToken.None);
        await connections.SaveAsync(tx, "https://A.example.com", "app", "An app", "https://a.example.com", "a-key", ["vault"], null, null, null, null, null, null, null, CancellationToken.None);
        await tx.CommitAsync(CancellationToken.None);
        await outside.QueueRevokeAsync(user, "google", "a-token", "label");
        // a request of an AI waits sealed (the row's own id is its owner; the real store needs a client and more, the seal is the same call)
        var pid = Guid.NewGuid();
        await data.ExecAsync("insert into tool_proposals (id, user_id, client_name, app_id, app_name, tool, danger, fingerprint, args_sealed, state) values ($1, $2, 'client', $3, 'app', 'tool', 'routine', $4, $5, 'waiting')", CancellationToken.None,
            pid, user, OldInstall.AppId, new string('f', 43), BackupHost.Box.Encrypt("{\"a\":1}", pid));
        await s.GetRequiredService<HubFlowStore>().CreateAsync("hub-state", "browser", "nonce", "hub-verifier", "https://example.com/cb");
        await ActivatorUtilities.CreateInstance<OidcFlowStore>(s).CreateAsync("oidc-state", "browser", "nonce", "oidc-verifier", "https://example.com/cb", null);
        await s.GetRequiredService<HubSettingsStore>().SaveSecretAsync("hub-secret");
        await s.GetRequiredService<HubJoinStore>().CreateAsync(new HubIdentity("join-sub", "join-sid", "name", "member", "an-id-token"), "https://hub.example.com", "name", null, null);
        var keys = s.GetRequiredService<HubKeyStore>();
        await keys.SaveKeyAsync("hub-app-key");
        await keys.SaveAiAsync("https://ai.example.com", null, "ai-app-key");

        await using var conn = await data.OpenConnectionAsync();
        var report = await SealedColumns.CheckAsync(conn, null, BackupHost.Box, CancellationToken.None);
        Assert.True(report.Ok, string.Join(", ", report.Columns.Where(c => c.Value.Unreadable > 0).Select(c => c.Key)));
        foreach (var place in SealedColumns.All) Assert.True(report.Columns.TryGetValue(place.Name, out var c) && c.Total >= 1, place.Name + " was not filled by this test: a place of the list nobody has seen open");
        Assert.NotNull(session);

        // and the other way round: a value sealed with another key does not open, so the check is not blind
        await using var other = await data.OpenConnectionAsync();
        var wrong = await SealedColumns.CheckAsync(other, null, new SecretBox(Convert.ToBase64String(Enumerable.Repeat((byte)3, 32).ToArray())), CancellationToken.None);
        Assert.Equal(report.Total, wrong.Unreadable);
    }

    /// <summary>The columns whose name says they hold a secret and that are NOT in the list, each with its reason (they hold a hash, a public value, or are not secret).</summary>
    private static readonly Dictionary<string, string> NamedButNotSealed = new()
    {
        ["users.password_hash"] = "an Argon2 hash",
        ["users.totp_last_step"] = "a counter",
        ["recovery_codes.code_hash"] = "a hash",
        ["oidc_apps.secret_hash"] = "a hash of the app's secret",
        ["oidc_apps.id_token_signed_response_alg"] = "the name of an algorithm (ES256 or RS256)",
        ["sessions.token_hash"] = "a hash",
        ["connected_apps.key_hash"] = "a hash of the app's key",
        ["app_connections.key_hash"] = "a hash",
        ["app_connections.ai_key_hash"] = "a hash",
        ["agent_tokens.token_hash"] = "a hash",
        ["files.owner_key"] = "the app's label of what a file is attached to (\"item:42\", base 023_files), never an authority and no key",
        ["sessions.form_token"] = "the form token of a session (SEC-04): useless without the session's cookie, whose hash is what is stored; the dump of the sessions is as protected as the database",
    };

    [Fact]
    public async Task Every_column_that_holds_a_secret_is_in_the_list_or_named_with_its_reason()
    {
        await using var h = await BackupHost.StartAsync();
        var columns = await h.Data.QueryAsync("""
            select table_name, column_name, data_type from information_schema.columns
            where table_schema = current_schema() and table_name not in ('schema_migrations')
            """, r => (Table: r.GetString(0), Column: r.GetString(1), Type: r.GetString(2)), CancellationToken.None);
        Assert.NotEmpty(columns);
        var listed = SealedColumns.All.Select(p => p.Table + "." + p.Field.Split(' ')[0]).ToHashSet();
        var settingValues = SealedColumns.All.Where(p => p.Table == "instance_settings").ToList();
        Assert.NotEmpty(settingValues);
        var unknown = new List<string>();
        foreach (var (table, column, type) in columns)
        {
            var name = table + "." + column;
            if (listed.Contains(name) || SealedColumns.NotSealed.ContainsKey(name) || NamedButNotSealed.ContainsKey(name)) continue;
            if (name == "instance_settings.value") continue;          // the settings' values: the sealed ones are listed by their key
            var secretLike = type == "bytea" || type == "text" && Regex.IsMatch(column, "sealed|secret|verifier|private|token|password|seed|key", RegexOptions.IgnoreCase) && !Regex.IsMatch(column, "hash|_id$|^key$|public|expires|last_|used_at|kind|name|label|prefix", RegexOptions.IgnoreCase);
            if (secretLike) unknown.Add($"{name} ({type})");
        }
        Assert.True(unknown.Count == 0, "These columns look like secrets and are neither in SealedColumns.All, in NotSealed nor in the reviewed list of this test (add the place to the list, or the reason): " + string.Join(", ", unknown));
        // every name of the lists is a real column (a column that was renamed does not hide behind its old entry)
        var real = columns.Select(c => c.Table + "." + c.Column).ToHashSet();
        foreach (var name in listed.Concat(SealedColumns.NotSealed.Keys)) Assert.Contains(name, real);
    }

    [Fact]
    public void Every_call_that_seals_with_the_secret_key_is_one_the_list_knows()
    {
        // The places that call Encrypt( in the app and in the base: a new one is a new sealed place and must be put in SealedColumns (or here, with the reason).
        var root = Root();
        var known = new Dictionary<string, string>
        {
            ["base/src/Base.Web/Hub/HubFlowStore.cs"] = "hub_flows.verifier",
            ["base/src/Base.Web/Oidc/OidcFlowStore.cs"] = "oidc_flows.verifier",
            ["base/src/Base.Web/Hub/HubSettings.cs"] = "hub.secret",
            ["base/src/Base.Web/Hub/HubKeys.cs"] = "hub.app_key, ai.app_key",
            ["base/src/Base.Accounts/Logic/AppConnectionStore.cs"] = "connect_asks.verifier_sealed, app_connections.key_sealed",
            ["base/src/Base.Accounts/Logic/PushStore.cs"] = "push_vapid.private_sealed, push_subscriptions.auth_sealed (WebPush.Encrypt is the message's own encryption)",
            ["base/src/Base.Accounts/Logic/UserStore.cs"] = "users.totp_secret",
            ["base/src/Base.Accounts/Logic/HubJoinStore.cs"] = "hub_joins.hint",
            ["base/src/Base.Accounts/Logic/OutsideStore.cs"] = "outside_*",
            ["base/src/Base.Web/Push/PushSender.cs"] = "the encryption of a push message (WebPush.Encrypt), nothing is stored",
            ["base/src/Base.Accounts/Logic/WebPush.cs"] = "the encryption of a push message, nothing is stored",
            ["base/src/Base.Accounts/Logic/SecretBox.cs"] = "the box itself",
            ["base/src/Base.Accounts/Logic/Rfc8188.cs"] = "the content coding of a push message and of a backup file, nothing is stored in a column",
            ["base/src/Base.Web/Backup/RecoveryKey.cs"] = "wraps the secret key with a recovery key into a file, no column",
            ["src/JulOS/Logic/Tools/ToolProposals.cs"] = "tool_proposals.args_sealed",
            ["src/JulOS.Core/Logic/Hub/IssuerKeys.cs"] = "oidc_keys.private_sealed",
            ["src/JulOS/Logic/Import/AccountPlanner.cs"] = "users.totp_secret and oidc_keys.private_sealed (the import)",
            ["src/JulOS/Logic/Vault/VaultStore.cs"] = "vault_entries.value",
            ["src/JulOS/Logic/Google/GoogleStore.cs"] = "google_client.secret_sealed",
        };
        var found = Directory.EnumerateFiles(Path.Combine(root, "src"), "*.cs", SearchOption.AllDirectories)
            .Concat(Directory.EnumerateFiles(Path.Combine(root, "base", "src"), "*.cs", SearchOption.AllDirectories))
            .Where(p => !p.Contains("/obj/") && !p.Contains("/bin/") && !p.Contains("Tests"))
            .Where(p => Regex.IsMatch(File.ReadAllText(p), @"\.Encrypt\("))
            .Select(p => Path.GetRelativePath(root, p).Replace('\\', '/')).Order().ToList();
        Assert.Empty(found.Except(known.Keys));
    }

    private static string Root()
    {
        var dir = new DirectoryInfo(AppContext.BaseDirectory);
        while (dir is not null && !File.Exists(Path.Combine(dir.FullName, "CLAUDE.md"))) dir = dir.Parent;
        return dir?.FullName ?? throw new InvalidOperationException("the root of the repository was not found");
    }
}
