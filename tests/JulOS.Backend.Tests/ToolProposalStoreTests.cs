using JulOS.Backend.Data;
using JulOS.Backend.Logic;

namespace JulOS.Backend.Tests;

/// <summary>
/// The store of approval requests (docs/TOOL-STATEMENTS.md): the limits inside the insert, one conditional move per state, an approval used once and only for the values it was given for, and the rule that a waiting request never expires
/// (owner's decision 4) while an approved one must be used within 5 minutes. No HTTP: the stores against the real database.
/// </summary>
public sealed class ToolProposalStoreTests
{
    private static readonly SecretBox Box = new(Convert.ToBase64String(Enumerable.Range(1, 32).Select(i => (byte)i).ToArray()));

    private sealed class Rig
    {
        public required TestDb Db; public required ManualTime Time; public required ToolProposalStore Store; public required McpClientStore Clients;
        public Guid User, Other, AiApp, Link, Link2, Client, Client2;
        public const string Fp = "AAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAAA";           // 43 characters
        public static string Fp2(int i) => i.ToString("D5").PadRight(43, 'B');

        public static async Task<Rig> CreateAsync(TestDb db)
        {
            var time = new ManualTime(DateTimeOffset.UtcNow);
            var ct = TestContext.Current.CancellationToken;
            var users = new UserStore(db.Data);
            var r = new Rig { Db = db, Time = time, Store = new ToolProposalStore(db.Data, Box, time), Clients = new McpClientStore(db.Data, time) };
            r.User = (await users.CreateAsync("jul", "x", Totp.NewSecret(), true, [], false, ct)).Id;
            r.Other = (await users.CreateAsync("anna", "x", Totp.NewSecret(), true, [], false, ct)).Id;
            var (ai, _) = await new AiAppStore(db.Data, time).CreateAsync("KI-App", ["tools", "statements"], ct);
            r.AiApp = ai!.Id;
            var links = new AppLinkStore(db.Data, Box, time);
            r.Link = (await links.SaveAsync("https://notes.example.com", "Notes", null, null, "https://notes.example.com/cb", null, ct)).Id;
            r.Link2 = (await links.SaveAsync("https://todo.example.com", "Todo", null, null, "https://todo.example.com/cb", null, ct)).Id;
            r.Client = (await r.Clients.CreateViaAsync(r.User, r.AiApp, "c1", "über die KI-App: Claude Code", ct)).Id;
            r.Client2 = (await r.Clients.CreateViaAsync(r.User, r.AiApp, "c2", "über die KI-App: Zweiter", ct)).Id;
            return r;
        }

        public Task<(ProposalAdd Result, ToolProposal? Row)> Add(string tool = "save_item", string fp = Fp, Guid? client = null, Guid? link = null, string json = """{"title":"x"}""", string danger = "routine") =>
            Store.AddAsync(User, client ?? Client, "Claude Code", link ?? Link, "Notes", tool, "Save", danger, fp, json, "preview", "reason", TestContext.Current.CancellationToken);
    }

    private static CancellationToken Ct => TestContext.Current.CancellationToken;

    private static Task<bool> Wiped(TestDb db, Guid id) => db.ScalarAsync<bool>("select args_sealed is null from tool_proposals where id = $1", id);

    [Fact]
    public async Task The_same_values_waiting_give_the_same_row_and_clear_gone_and_other_values_are_a_new_request()
    {
        await using var db = await TestDb.CreateAsync();
        var r = await Rig.CreateAsync(db);
        var (first, a) = await r.Add();
        Assert.Equal(ProposalAdd.Created, first);
        Assert.Equal("waiting", a!.State);
        await r.Store.MarkGoneAsync(r.Client, a.Id, Ct);
        Assert.True((await r.Store.GetAsync(r.User, a.Id, Ct))!.Gone);
        var (again, b) = await r.Add();
        Assert.Equal(ProposalAdd.Existing, again);
        Assert.Equal(a.Id, b!.Id);
        Assert.False(b.Gone);                                                                                  // the agent asked again: it is waiting again
        Assert.Equal(1, await db.ScalarAsync<long>("select count(*) from tool_proposals"));
        Assert.Equal(ProposalAdd.Created, (await r.Add(fp: Rig.Fp2(1))).Result);                              // other values
        Assert.Equal(ProposalAdd.Created, (await r.Add(link: r.Link2)).Result);                              // another app
        Assert.Equal(ProposalAdd.Created, (await r.Add(client: r.Client2)).Result);                          // another client
    }

    [Fact]
    public async Task The_limits_are_five_waiting_per_client_twenty_per_person_and_ten_new_per_client_per_hour_checked_in_the_insert()
    {
        await using var db = await TestDb.CreateAsync();
        var r = await Rig.CreateAsync(db);
        for (var i = 0; i < ToolProposalStore.MaxWaitingPerClient; i++) Assert.Equal(ProposalAdd.Created, (await r.Add(fp: Rig.Fp2(i))).Result);
        Assert.Equal(ProposalAdd.Limit, (await r.Add(fp: Rig.Fp2(99))).Result);                              // the sixth waiting one of this client
        Assert.Equal(ProposalAdd.Created, (await r.Add(fp: Rig.Fp2(100), client: r.Client2)).Result);         // another client is not blocked

        // ten new per client per hour, also when they are denied at once
        await using var db2 = await TestDb.CreateAsync();
        var q = await Rig.CreateAsync(db2);
        for (var i = 0; i < ToolProposalStore.MaxNewPerClientPerHour; i++)
        {
            var (res, row) = await q.Add(fp: Rig.Fp2(i));
            Assert.Equal(ProposalAdd.Created, res);
            await q.Store.DenyAsync(q.User, row!.Id, Ct);
        }
        Assert.Equal(ProposalAdd.Limit, (await q.Add(fp: Rig.Fp2(50))).Result);
        q.Time.Advance(TimeSpan.FromMinutes(61));
        Assert.Equal(ProposalAdd.Created, (await q.Add(fp: Rig.Fp2(51))).Result);

        // twenty waiting per person (five clients of five each would be 25: the person's limit stops at 20)
        await using var db3 = await TestDb.CreateAsync();
        var p = await Rig.CreateAsync(db3);
        for (var c = 0; c < 4; c++)
        {
            var client = (await p.Clients.CreateViaAsync(p.User, p.AiApp, "x" + c, "über die KI-App: X" + c, Ct)).Id;
            for (var i = 0; i < 5; i++) Assert.Equal(ProposalAdd.Created, (await p.Add(fp: Rig.Fp2(c * 10 + i), client: client)).Result);
        }
        var fifth = (await p.Clients.CreateViaAsync(p.User, p.AiApp, "x9", "über die KI-App: X9", Ct)).Id;
        Assert.Equal(ProposalAdd.Limit, (await p.Add(fp: Rig.Fp2(77), client: fifth)).Result);
    }

    [Fact]
    public async Task Parallel_adds_cannot_pass_the_limits_together_per_client_and_per_person()
    {
        // under READ COMMITTED a count and an insert alone let calls at the same moment each see room: the person's advisory lock makes them take turns
        await using var db = await TestDb.CreateAsync();
        var r = await Rig.CreateAsync(db);
        var results = await Task.WhenAll(Enumerable.Range(0, 20).Select(i => r.Add(fp: Rig.Fp2(i))));
        Assert.Equal(ToolProposalStore.MaxWaitingPerClient, results.Count(x => x.Result == ProposalAdd.Created));
        Assert.Equal(20 - ToolProposalStore.MaxWaitingPerClient, results.Count(x => x.Result == ProposalAdd.Limit));
        Assert.Equal(ToolProposalStore.MaxWaitingPerClient, await db.ScalarAsync<long>("select count(*) from tool_proposals where client_id = $1 and state = 'waiting'", r.Client));

        // the person's limit of 20 across clients, 7 clients at once with 5 tries each
        await using var db2 = await TestDb.CreateAsync();
        var p = await Rig.CreateAsync(db2);
        var clients = new List<Guid>();
        for (var c = 0; c < 7; c++) clients.Add((await p.Clients.CreateViaAsync(p.User, p.AiApp, "x" + c, "über die KI-App: X" + c, Ct)).Id);
        var many = await Task.WhenAll(clients.SelectMany((client, c) => Enumerable.Range(0, 5).Select(i => p.Add(fp: Rig.Fp2(c * 10 + i), client: client))));
        Assert.Equal(ToolProposalStore.MaxWaitingPerPerson, many.Count(x => x.Result == ProposalAdd.Created));
        Assert.Equal(ToolProposalStore.MaxWaitingPerPerson, await db2.ScalarAsync<long>("select count(*) from tool_proposals where user_id = $1 and state = 'waiting'", p.User));

        // the same values at the same moment make one row, not two
        await using var db3 = await TestDb.CreateAsync();
        var q = await Rig.CreateAsync(db3);
        var same = await Task.WhenAll(Enumerable.Range(0, 8).Select(_ => q.Add()));
        Assert.Equal(1, same.Count(x => x.Result == ProposalAdd.Created));
        Assert.Equal(1, await db3.ScalarAsync<long>("select count(*) from tool_proposals"));
    }

    [Fact]
    public async Task The_values_are_sealed_bound_to_the_row_and_wiped_when_the_request_ends_by_any_way()
    {
        await using var db = await TestDb.CreateAsync();
        var r = await Rig.CreateAsync(db);
        const string secret = """{"title":"MARKER-4711"}""";
        var (_, row) = await r.Add(json: secret);
        var sealedBytes = await db.ScalarAsync<byte[]>("select args_sealed from tool_proposals where id = $1", row!.Id);
        Assert.DoesNotContain("MARKER-4711", System.Text.Encoding.UTF8.GetString(sealedBytes));
        Assert.Equal(secret, await r.Store.ValuesAsync(r.User, row.Id, Ct));
        Assert.Null(Box.Decrypt(sealedBytes, Guid.NewGuid()));                                                // bound to the row: another id does not open it
        Assert.Null(await r.Store.ValuesAsync(r.Other, row.Id, Ct));                                          // another person gets nothing

        foreach (var end in new Func<ToolProposal, Task>[]
        {
            p => r.Store.DenyAsync(r.User, p.Id, Ct),
            p => r.Store.EndAsync(r.Client, p.Id, "gone_away", Ct),
            p => r.Store.CancelOpenAsync(r.Client, null, "x", Ct),
        })
        {
            var (_, fresh) = await r.Add(fp: Rig.Fp2(Random.Shared.Next(1000, 9999)), json: secret);
            await end(fresh!);
            Assert.True(await Wiped(db, fresh!.Id));
        }
    }

    [Fact]
    public async Task Allow_needs_the_fingerprint_of_the_sheet_and_works_once_and_only_for_this_person()
    {
        await using var db = await TestDb.CreateAsync();
        var r = await Rig.CreateAsync(db);
        var (_, row) = await r.Add();
        Assert.Null(await r.Store.ApproveAsync(r.User, row!.Id, Rig.Fp2(1), false, Ct));                      // another fingerprint
        Assert.Null(await r.Store.ApproveAsync(r.Other, row.Id, Rig.Fp, false, Ct));                          // another person (the admin too: the id of the person decides)
        var ok = await r.Store.ApproveAsync(r.User, row.Id, Rig.Fp, true, Ct);
        Assert.Equal("approved", ok!.State);
        Assert.True(ok.Stp);
        Assert.True((r.Time.GetUtcNow() + ToolProposalStore.UsableFor - ok.UsableUntil!.Value).Duration() < TimeSpan.FromMilliseconds(1));      // the database keeps microseconds
        Assert.Null(await r.Store.ApproveAsync(r.User, row.Id, Rig.Fp, true, Ct));                            // a second tap
        Assert.Null(await r.Store.DenyAsync(r.Other, row.Id, Ct));
        Assert.Equal("denied", (await r.Store.DenyAsync(r.User, row.Id, Ct))!.State);                         // an approved, unused request can still be denied
        Assert.Null(await r.Store.ApproveAsync(r.User, row.Id, Rig.Fp, true, Ct));
    }

    [Fact]
    public async Task An_approval_is_used_once_only_for_the_same_person_client_app_tool_and_values_and_only_within_five_minutes()
    {
        await using var db = await TestDb.CreateAsync();
        var r = await Rig.CreateAsync(db);
        var (_, row) = await r.Add();
        var id = row!.Id;
        Assert.Null(await r.Store.TakeApprovedAsync(id, r.User, r.Client, r.Link, "save_item", Rig.Fp, Ct));  // not approved yet
        await r.Store.ApproveAsync(r.User, id, Rig.Fp, false, Ct);
        // every other value fails and does not use the approval up
        Assert.Null(await r.Store.TakeApprovedAsync(id, r.User, r.Client, r.Link, "save_item", Rig.Fp2(1), Ct));
        Assert.Null(await r.Store.TakeApprovedAsync(id, r.User, r.Client, r.Link, "delete_item", Rig.Fp, Ct));
        Assert.Null(await r.Store.TakeApprovedAsync(id, r.User, r.Client2, r.Link, "save_item", Rig.Fp, Ct));
        Assert.Null(await r.Store.TakeApprovedAsync(id, r.User, r.Client, r.Link2, "save_item", Rig.Fp, Ct));
        Assert.Null(await r.Store.TakeApprovedAsync(id, r.Other, r.Client, r.Link, "save_item", Rig.Fp, Ct));
        var taken = await r.Store.TakeApprovedAsync(id, r.User, r.Client, r.Link, "save_item", Rig.Fp, Ct);
        Assert.Equal("used", taken!.State);
        Assert.True(await Wiped(db, id));      // nobody needs the values now
        Assert.Null(await r.Store.TakeApprovedAsync(id, r.User, r.Client, r.Link, "save_item", Rig.Fp, Ct));          // once
        Assert.Equal("done", (await r.Store.EndAsync(r.Client, id, "ok", Ct))!.State);
        Assert.Null(await r.Store.EndAsync(r.Client, id, "failed", Ct));                                              // the first end counts

        // 5 minutes
        var (_, late) = await r.Add(fp: Rig.Fp2(5));
        await r.Store.ApproveAsync(r.User, late!.Id, Rig.Fp2(5), false, Ct);
        r.Time.Advance(ToolProposalStore.UsableFor + TimeSpan.FromSeconds(1));
        Assert.Null(await r.Store.TakeApprovedAsync(late.Id, r.User, r.Client, r.Link, "save_item", Rig.Fp2(5), Ct));
        Assert.Equal(1, await r.Store.TickAsync(Ct));
        Assert.Equal("expired", (await r.Store.GetAsync(r.User, late.Id, Ct))!.State);                                  // "Not run"
    }

    [Fact]
    public async Task A_waiting_request_never_expires_but_an_unused_approval_does_and_a_used_one_without_an_end_fails()
    {
        await using var db = await TestDb.CreateAsync();
        var r = await Rig.CreateAsync(db);
        var (_, waiting) = await r.Add();
        r.Time.Advance(TimeSpan.FromDays(30));
        Assert.Equal(0, await r.Store.TickAsync(Ct));
        Assert.Equal("waiting", (await r.Store.GetAsync(r.User, waiting!.Id, Ct))!.State);
        Assert.NotNull(await r.Store.ValuesAsync(r.User, waiting.Id, Ct));                                              // still there for the sheet

        var (_, used) = await r.Add(fp: Rig.Fp2(1));
        await r.Store.ApproveAsync(r.User, used!.Id, Rig.Fp2(1), false, Ct);
        await r.Store.TakeApprovedAsync(used.Id, r.User, r.Client, r.Link, "save_item", Rig.Fp2(1), Ct);
        r.Time.Advance(ToolProposalStore.NoEndAfter + TimeSpan.FromSeconds(1));
        await r.Store.TickAsync(Ct);
        var after = await r.Store.GetAsync(r.User, used.Id, Ct);
        Assert.Equal("failed", after!.State);
        Assert.Equal("no_end", after.ResultCode);
    }

    [Fact]
    public async Task The_values_of_a_gone_request_go_to_the_worker_once_own_client_only_and_only_while_approved()
    {
        await using var db = await TestDb.CreateAsync();
        var r = await Rig.CreateAsync(db);
        var (_, row) = await r.Add(json: """{"title":"later"}""");
        var id = row!.Id;
        Assert.Null(await r.Store.TakeValuesAsync(r.Client, id, Ct));                                                   // not gone, not approved
        await r.Store.MarkGoneAsync(r.Client, id, Ct);
        Assert.Null(await r.Store.TakeValuesAsync(r.Client, id, Ct));                                                   // gone, but waiting
        await r.Store.ApproveAsync(r.User, id, Rig.Fp, false, Ct);
        Assert.Null(await r.Store.TakeValuesAsync(r.Client2, id, Ct));                                                  // another client of the same app
        var got = await r.Store.TakeValuesAsync(r.Client, id, Ct);
        Assert.Equal("save_item", got!.Value.Tool);
        Assert.Equal("""{"title":"later"}""", got.Value.Arguments);
        Assert.True(await Wiped(db, id));         // unsealed for that one use only
        Assert.Null(await r.Store.TakeValuesAsync(r.Client, id, Ct));                                                   // once
        // the approval itself is still usable by the statement that follows
        Assert.Equal("used", (await r.Store.TakeApprovedAsync(id, r.User, r.Client, r.Link, "save_item", Rig.Fp, Ct))!.State);

        // an approved request that is not gone gives no values to the key door (the agent that waits has them)
        var (_, live) = await r.Add(fp: Rig.Fp2(1));
        await r.Store.ApproveAsync(r.User, live!.Id, Rig.Fp2(1), false, Ct);
        Assert.Null(await r.Store.TakeValuesAsync(r.Client, live.Id, Ct));
    }

    [Fact]
    public async Task The_end_cancels_open_requests_and_a_gone_client_cancels_them_in_the_tick_and_finished_rows_are_pruned_but_open_ones_never()
    {
        await using var db = await TestDb.CreateAsync();
        var r = await Rig.CreateAsync(db);
        var (_, open) = await r.Add();
        Assert.Equal("cancelled", (await r.Store.EndAsync(r.Client, open!.Id, "cancelled_by_agent", Ct))!.State);
        var (_, orphan) = await r.Add(fp: Rig.Fp2(1));
        await r.Clients.DeleteAsync(r.Client, Ct);                                                                         // the row loses its client (set null)
        Assert.Equal(1, await r.Store.TickAsync(Ct));
        Assert.Equal("cancelled", (await r.Store.GetAsync(r.User, orphan!.Id, Ct))!.State);
        Assert.Equal("client_gone", (await r.Store.GetAsync(r.User, orphan.Id, Ct))!.ResultCode);
        Assert.Null(await r.Store.ApproveAsync(r.User, orphan.Id, Rig.Fp2(1), false, Ct));

        // prune: finished rows beyond the newest 500 go, a waiting one stays
        await using var db2 = await TestDb.CreateAsync();
        var q = await Rig.CreateAsync(db2);
        var (_, keep) = await q.Add(fp: Rig.Fp2(1), client: q.Client2);
        await db2.ExecAsync("insert into tool_proposals (user_id, client_name, link_id, app_name, tool, danger, fingerprint, state, created_at) select $1, 'c', $2, 'Notes', 't', 'routine', repeat('C', 43), 'done', now() - make_interval(secs => i) from generate_series(1, 510) i", q.User, q.Link);
        await q.Add(fp: Rig.Fp2(2));                                                                                       // an insert prunes
        Assert.Equal(ToolProposalStore.Keep, await db2.ScalarAsync<long>("select count(*) from tool_proposals where state = 'done'"));
        Assert.NotNull(await q.Store.GetAsync(q.User, keep!.Id, Ct));
    }
}
