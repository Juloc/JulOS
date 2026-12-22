using System.Diagnostics;
using System.Net;
using Base.Data;
using Base.Service;
using JulOS.Google;
using JulOS.Tests.Import;
using Microsoft.Extensions.DependencyInjection;

namespace JulOS.Tests.Google;

/// <summary>
/// A deleted person and their Google access (decision 146): every linked app with the right hears <c>revoke</c> BEFORE the person is removed, an app that does not answer never stops the deletion and is tried again for 24 hours with
/// only the person's id at the apps and the link kept. Every app is a stand-in in this process.
/// </summary>
public class GoogleDeletingTests
{
    private sealed class World : IAsyncDisposable
    {
        public GoogleWorld Base = null!;
        public FakeGrantApps Apps = null!;
        public Guid MemberSub;

        public static async Task<World> StartAsync()
        {
            var w = new World { Base = await GoogleWorld.StartAsync() };
            await w.Base.LinkSignInAsync(w.Base.TodoId, GoogleWorld.Todo, "todo-client");
            await w.Base.LinkSignInAsync(w.Base.NotesId, GoogleWorld.Notes, "notes-client");
            await w.Base.LinkSignInAsync(w.Base.ThirdId, GoogleWorld.Third, "third-client");
            w.MemberSub = await w.Base.SubAsync(OldInstall.MemberId);
            w.Apps = w.Base.Apps();
            return w;
        }

        public async Task DeleteMemberAsync()
        {
            var answer = await Base.Host.PostAsync("/people/" + OldInstall.MemberId + "/delete", Base.Host.Owner, OldInstall.OwnerId);
            Assert.True(answer.Status == HttpStatusCode.SeeOther, answer.Html);
            Assert.Equal(0, await Base.Host.CountAsync("select count(*) from users where id = $1", OldInstall.MemberId));
        }

        public async Task RetryAsync()
        {
            await using var scope = Base.Host.Centre.Kit.App.Services.CreateAsyncScope();
            var done = await scope.ServiceProvider.GetRequiredService<RequestScope>().Run(scope.ServiceProvider.GetRequiredService<RetryGoogleRevokes>(), default, CancellationToken.None);
            Assert.True(done.Ok);
        }

        public Task<long> QueuedAsync() => Base.Host.CountAsync("select count(*) from google_revokes");

        public ValueTask DisposeAsync() => Base.DisposeAsync();
    }

    [Fact]
    public async Task Deleting_a_person_sends_revoke_to_every_linked_app_with_the_right_before_the_person_is_removed()
    {
        await using var w = await World.StartAsync();
        var stillThere = new List<long>();
        foreach (var origin in new[] { GoogleWorld.Todo, GoogleWorld.Notes })
            w.Apps.Answer[origin] = async (_, _) =>
            {
                var there = await w.Base.Host.CountAsync("select count(*) from users u join person_sub p on p.user_id = u.id where u.id = $1", OldInstall.MemberId);
                lock (stillThere) stillThere.Add(there);
                return FakeGrantApps.Json("""{"revoked":true}""");
            };
        await w.DeleteMemberAsync();
        Assert.Equal([1L, 1L], stillThere);
        Assert.Equal([GoogleWorld.Notes, GoogleWorld.Todo], w.Apps.Calls.Select(c => c.Origin).Order());          // Third has no right
        Assert.All(w.Apps.Calls, c => Assert.Equal(("revoke", w.MemberSub.ToString()), (c.Action, c.Jwt.Subject)));
        Assert.Equal(0, await w.QueuedAsync());
    }

    [Fact]
    public async Task An_app_that_hangs_does_not_stop_the_deletion_and_is_queued_with_only_the_sub_and_the_link()
    {
        await using var w = await World.StartAsync();
        w.Base.Host.Centre.Kit.App.Services.GetRequiredService<GoogleGrantCaller>().RevokeTimeout = TimeSpan.FromSeconds(2);
        w.Apps.Hangs(GoogleWorld.Notes);
        var time = Stopwatch.StartNew();
        await w.DeleteMemberAsync();
        Assert.InRange(time.Elapsed, TimeSpan.Zero, TimeSpan.FromSeconds(12));
        Assert.Contains(w.Apps.Calls, c => c.Origin == GoogleWorld.Todo);
        Assert.Equal(1, await w.QueuedAsync());
        Assert.Equal(1, await w.Base.Host.CountAsync("select count(*) from google_revokes where connected_app_id = $1 and sub = $2", w.Base.NotesId, w.MemberSub));
        var columns = await w.Base.Host.Centre.Data.QueryAsync("select column_name::text from information_schema.columns where table_schema = current_schema() and table_name = 'google_revokes'", r => r.GetString(0), CancellationToken.None);
        Assert.Equal(["attempts", "connected_app_id", "created_at", "next_at", "sub"], columns.Order());
    }

    [Fact]
    public async Task The_queue_tries_again_until_the_app_answers()
    {
        await using var w = await World.StartAsync();
        w.Apps.Fails(GoogleWorld.Notes);
        await w.DeleteMemberAsync();
        w.Apps.Calls.Clear();

        await w.RetryAsync();          // not due yet
        Assert.Empty(w.Apps.Calls);
        w.Base.Host.Centre.Clock.Advance(TimeSpan.FromMinutes(1.1));
        await w.RetryAsync();
        Assert.Equal([GoogleWorld.Notes], w.Apps.Calls.Select(c => c.Origin));
        Assert.Equal(1, await w.QueuedAsync());

        w.Apps.Answer.Clear();
        w.Base.Host.Centre.Clock.Advance(TimeSpan.FromHours(2));
        await w.RetryAsync();
        Assert.All(w.Apps.Calls, c => Assert.Equal(("revoke", w.MemberSub.ToString()), (c.Action, c.Jwt.Subject)));
        Assert.Equal(2, w.Apps.Calls.Count);
        Assert.Equal(0, await w.QueuedAsync());
    }

    [Fact]
    public async Task After_24_hours_the_queued_revoke_is_dropped_and_so_is_one_of_a_link_that_ended()
    {
        await using var w = await World.StartAsync();
        w.Apps.Fails(GoogleWorld.Notes);
        w.Apps.Fails(GoogleWorld.Todo);
        await w.DeleteMemberAsync();
        Assert.Equal(2, await w.QueuedAsync());
        await w.Base.Host.Centre.Data.ExecAsync("update connected_apps set revoked_at = now() where id = $1", CancellationToken.None, w.Base.TodoId);
        w.Apps.Calls.Clear();
        w.Base.Host.Centre.Clock.Advance(TimeSpan.FromMinutes(2));
        await w.RetryAsync();
        Assert.Equal([GoogleWorld.Notes], w.Apps.Calls.Select(c => c.Origin));          // the ended link hears nothing
        Assert.Equal(1, await w.QueuedAsync());

        w.Base.Host.Centre.Clock.Advance(TimeSpan.FromHours(24));
        w.Apps.Calls.Clear();
        await w.RetryAsync();
        Assert.Empty(w.Apps.Calls);
        Assert.Equal(0, await w.QueuedAsync());
    }
}
