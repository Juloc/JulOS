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
    public async Task Apps_that_existed_before_scopes_get_ai_and_the_table_refuses_an_unknown_scope()
    {
        await using var db = await TestDb.CreateAsync();
        // so sieht eine App aus, die vor den Rechten angelegt wurde: die Spalte fehlt in der Anweisung, die Vorgabe gibt ai
        await db.ExecAsync("insert into ai_apps (name, key_hash, key_hint, allowed) values ('Alt', '\\x01', 'abcd', array['openai'])");
        Assert.Equal("ai", await db.ScalarAsync<string>("select array_to_string(scopes, ',') from ai_apps where name = 'Alt'"));
        // seit Migration 037 darf die Liste leer sein (der Schluessel einer App, deren KI ueber die KI-App laeuft, dient nur dem Entkoppeln); Unbekanntes bleibt verboten
        await db.ExecAsync("update ai_apps set scopes = '{}'");
        var unknown = await Assert.ThrowsAsync<Npgsql.PostgresException>(() => db.ExecAsync("update ai_apps set scopes = array['ai', 'root']"));
        Assert.Equal("23514", unknown.SqlState);
    }
}
