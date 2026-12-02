namespace JulOS.Backend.Tests;

public sealed class MigratorTests
{
    [Fact]
    public async Task Applies_all_scripts_once_and_is_repeatable()
    {
        await using var db = await TestDb.CreateAsync();
        var second = await new JulOS.Backend.Data.Migrator(db.Data).RunAsync(TestContext.Current.CancellationToken);
        Assert.Empty(second);
        Assert.Equal(5L, await db.ScalarAsync<long>("select count(*) from information_schema.tables where table_schema = current_schema() and table_name in ('users','recovery_codes','sessions','connections','schema_migrations')"));
    }

    [Fact]
    public async Task User_names_are_unique_ignoring_case_and_sessions_follow_their_user()
    {
        await using var db = await TestDb.CreateAsync();
        await db.ExecAsync("insert into users (name, password_hash, totp_secret) values ('Jul', 'x', 'y')");
        var duplicate = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.ExecAsync("insert into users (name, password_hash, totp_secret) values ('JUL', 'x', 'y')"));
        Assert.Equal("23505", duplicate.SqlState);
        await db.ExecAsync("insert into sessions (hash, user_id, created_at, last_seen, rotated_at) select 'h', id, now(), now(), now() from users");
        await db.ExecAsync("delete from users");
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from sessions"));
    }

    [Fact]
    public async Task The_keys_of_apps_have_a_known_set_of_scopes_that_may_be_empty_and_the_ai_of_JulOS_is_gone()
    {
        await using var db = await TestDb.CreateAsync();
        // seit Migration 040 (Teil A6) gibt es das Recht ai nicht mehr und keine Spalten der KI; die Liste darf leer sein (der Schluessel dient dann nur dem Trennen), Unbekanntes bleibt verboten
        await db.ExecAsync("insert into ai_apps (name, key_hash, key_hint) values ('Neu', '\\x01', 'abcd')");
        Assert.Equal("", await db.ScalarAsync<string>("select array_to_string(scopes, ',') from ai_apps where name = 'Neu'"));
        await db.ExecAsync("update ai_apps set scopes = array['signin', 'notify', 'bindings', 'tools']");
        foreach (var bad in new[] { "array['ai']", "array['root']", "array['tools', 'ai']" })
            Assert.Equal("23514", (await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.ExecAsync("update ai_apps set scopes = " + bad))).SqlState);
        foreach (var gone in new[] { "ai_providers", "ai_usage", "ai_usage_person" })
            Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from pg_class where relname = '" + gone + "' and relnamespace = current_schema()::regnamespace"));
        foreach (var column in new[] { "allowed", "daily_tokens", "monthly_tokens", "rate_per_minute", "allow_files" })
            Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from information_schema.columns where table_name = 'ai_apps' and column_name = '" + column + "' and table_schema = current_schema()"));
    }

    [Fact]
    public async Task An_access_for_AI_agents_always_belongs_to_the_key_of_an_app_and_has_no_key_of_its_own()
    {
        await using var db = await TestDb.CreateAsync();
        await db.ExecAsync("insert into users (name, password_hash, totp_secret) values ('Jul', 'x', 'y')");
        // ohne App-Schluessel und Client-Kennung gibt es keinen Zugang (kein eigener Schluessel mehr: die Spalten key_hash, key_hint, expires_at sind weg)
        var none = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.ExecAsync("insert into mcp_clients (user_id, name) select id, 'Eigener' from users"));
        Assert.Equal("23502", none.SqlState);
        foreach (var column in new[] { "key_hash", "key_hint", "expires_at" })
            Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from information_schema.columns where table_name = 'mcp_clients' and column_name = '" + column + "' and table_schema = current_schema()"));
        await db.ExecAsync("insert into ai_apps (name, key_hash, key_hint, scopes) values ('KI', '\\x02', 'wxyz', array['tools'])");
        await db.ExecAsync("insert into mcp_clients (user_id, name, via_app_id, via_client) select u.id, 'über die KI-App: X', a.id, 'x' from users u, ai_apps a");
        // mit dem App-Schluessel gehen seine Zugaenge
        await db.ExecAsync("delete from ai_apps");
        Assert.Equal(0L, await db.ScalarAsync<long>("select count(*) from mcp_clients"));
    }
}
