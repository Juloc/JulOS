using Base.Data;
using System.Net;
using JulOS.Links;
using JulOS.Tests.Import;
using Microsoft.Extensions.Logging.Abstractions;

namespace JulOS.Tests.Links;

/// <summary>An app that renews its key gets a new entry at the AI app; what the AI app holds must follow what the database holds, also when the grant does not commit (LVN-01).</summary>
public sealed class LinkRenewalTests
{
    private static AiPendingWorker Worker(LinksHost h) => new(h.Centre.Data, h.Ai, TimeProvider.System, NullLogger<AiPendingWorker>.Instance);

    private static async Task<HttpStatusCode> ReconnectAsync(LinksHost h)
    {
        var p = LinksHost.Pkce.New();
        var url = LinksHost.ConnectUrl(p, "signin,ai");
        var (_, code) = await h.AllowAsync(url, h.Owner, OldInstall.OwnerId, "signin", "ai");
        Assert.NotNull(code);
        return (await h.ExchangeAsync(code!, p)).Status;
    }

    [Fact]
    public async Task A_grant_whose_transaction_fails_leaves_the_old_entry_and_removes_the_new_one()
    {
        await using var h = await LinksHost.StartAsync();
        await h.ConnectAsync("signin,ai");
        var old = Assert.Single(h.Ai.Entries).Key;
        var linked = await h.ScalarAsync<Guid>("select ai_remote_id from app_links");
        Assert.Equal(old, linked);

        // the grant fails AFTER the entry was renewed (the write of the link): the whole transaction rolls back
        await h.Centre.Data.ExecAsync("create function julos_fail() returns trigger language plpgsql as $$ begin raise exception 'test: the link cannot be written'; end $$", CancellationToken.None);
        await h.Centre.Data.ExecAsync("create trigger julos_fail before update on app_links for each row execute function julos_fail()", CancellationToken.None);
        Assert.NotEqual(HttpStatusCode.OK, await ReconnectAsync(h));

        Assert.Equal(old, Assert.Single(h.Ai.Entries).Key);          // the old entry is still there, the new one is gone again
        Assert.Equal(old, await h.ScalarAsync<Guid>("select ai_remote_id from app_links"));
        Assert.Equal(0, await h.CountAsync("select count(*) from ai_entries_pending"));
    }

    [Fact]
    public async Task When_the_new_entry_cannot_be_removed_after_a_failed_grant_its_mark_stays_and_the_worker_removes_it()
    {
        await using var h = await LinksHost.StartAsync();
        await h.ConnectAsync("signin,ai");
        await h.Centre.Data.ExecAsync("create function julos_fail() returns trigger language plpgsql as $$ begin raise exception 'test: the link cannot be written'; end $$", CancellationToken.None);
        await h.Centre.Data.ExecAsync("create trigger julos_fail before update on app_links for each row execute function julos_fail()", CancellationToken.None);
        h.Ai.FailDelete = true;
        Assert.NotEqual(HttpStatusCode.OK, await ReconnectAsync(h));
        Assert.Equal(2, h.Ai.Entries.Count);
        Assert.Equal(1, await h.CountAsync("select count(*) from ai_entries_pending"));

        h.Ai.FailDelete = false;
        Assert.Equal(0, await Worker(h).RetryAsync(TimeSpan.Zero, CancellationToken.None));
        Assert.Single(h.Ai.Entries);
        Assert.Equal(0, await h.CountAsync("select count(*) from ai_entries_pending"));
    }

    [Fact]
    public async Task A_committed_renewal_removes_the_old_entry_through_the_pending_list_and_the_new_one_takes_the_name()
    {
        await using var h = await LinksHost.StartAsync();
        await h.ConnectAsync("signin,ai");
        var old = Assert.Single(h.Ai.Entries).Key;

        Assert.Equal(HttpStatusCode.OK, await ReconnectAsync(h));
        Assert.Equal(2, h.Ai.Entries.Count);          // the old one waits for the commit's worker, not deleted inside the transaction
        Assert.Equal(1, await h.CountAsync("select count(*) from ai_entries_pending"));          // the old one only: the mark of the new one went with the commit
        var current = await h.ScalarAsync<Guid>("select ai_remote_id from app_links");
        Assert.NotEqual(old, current);

        Assert.Equal(0, await Worker(h).RetryAsync(TimeSpan.Zero, CancellationToken.None));
        Assert.Equal(current, Assert.Single(h.Ai.Entries).Key);
        Assert.Equal("Todo", h.Ai.Entries[current]);
    }

    [Fact]
    public async Task The_worker_leaves_a_row_younger_than_the_minimum_age_alone()
    {
        await using var h = await LinksHost.StartAsync();
        await h.ConnectAsync("signin,ai");
        Assert.Equal(HttpStatusCode.OK, await ReconnectAsync(h));
        Assert.Equal(0, await Worker(h).RetryAsync(AiPendingWorker.MinAge, CancellationToken.None));
        Assert.Equal(2, h.Ai.Entries.Count);
    }
}
