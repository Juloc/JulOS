using System.Collections.Concurrent;
using Base.Core;
using Base.Data;
using Base.Service;
using JulOS.Store;
using JulOS.Tests.Import;
using JulOS.Tests.Links;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.Logging;

namespace JulOS.Tests.Store;

/// <summary>The sources of apps (decision 156): who may, which person is named to the docker app, the refusals, and that the token of a private source goes through once and stays nowhere. Every address and token is made up (SEC-06).</summary>
public class StoreSourceServiceTests
{
    private const string Token = "throwaway-source-token-0000000000000001";

    private static readonly SourceInput Acme = new("Acme", "https://git.example.com/acme/store", null, null, null);

    private static async Task<Result<TOut>> RunAsync<TIn, TOut>(StoreHost h, string session, Func<IServiceProvider, Service<TIn, TOut>> service, TIn input, string? pressed = null)
    {
        await using var scope = h.Links.Centre.Kit.App.Services.CreateAsyncScope();
        var rs = scope.ServiceProvider.GetRequiredService<RequestScope>();
        rs.Enter();
        rs.SetClient(new ClientInfo(AppKit.Ip, "test agent"));
        await rs.ResolveCallerAsync(session, CancellationToken.None);
        // what the page pipeline does for a post whose form carried the purpose (AUTH-15); internal to the base, so by reflection (as SetupServiceTests)
        if (pressed is not null) typeof(RequestScope).GetMethod("ConfirmByButton", System.Reflection.BindingFlags.Instance | System.Reflection.BindingFlags.NonPublic)!.Invoke(rs, [pressed]);
        return await rs.Run(service(scope.ServiceProvider), input, CancellationToken.None);
    }

    private static Task<Result<StoreSource>> AddAsync(StoreHost h, SourceInput input, string? session = null) =>
        RunAsync(h, session ?? h.Owner, s => s.GetRequiredService<AddStoreSource>(), input, AddStoreSource.Purpose);

    private static Task<Result<StoreSourcesView>> ReadAsync(StoreHost h, string? session = null) => RunAsync(h, session ?? h.Owner, s => s.GetRequiredService<ReadStoreSources>(), default(None));

    private static Task<Result<None>> RemoveAsync(StoreHost h, Guid id, bool confirm, string? session = null) =>
        RunAsync(h, session ?? h.Owner, s => s.GetRequiredService<RemoveStoreSource>(), new SourceRemoveInput(id, confirm), RemoveStoreSource.Purpose);

    [Fact]
    public async Task Every_call_names_the_signed_in_person_by_the_sub_the_apps_know_them_by()
    {
        await using var h = await StoreHost.StartAsync();
        var added = await AddAsync(h, Acme);
        Assert.True(added.Ok, added.Error?.Code);
        Assert.True((await RunAsync(h, h.Owner, s => s.GetRequiredService<FetchStoreSource>(), new SourceKeyInput(added.Value.Id))).Ok);
        var list = await ReadAsync(h);
        Assert.Equal("Acme", Assert.Single(list.Value.Sources!).Name);
        Assert.True((await RemoveAsync(h, added.Value.Id, false)).Ok);
        Assert.Equal(4, h.Docker.SourceCalls.Count);
        // the sub of the sign-in centre, not the person's id
        Assert.All(h.Docker.SourceCalls, x => Assert.Equal(OldInstall.OwnerSub.ToString("D"), x.Person));
        Assert.NotEqual(OldInstall.OwnerId, OldInstall.OwnerSub);
    }

    [Fact]
    public async Task Another_administrator_is_refused_by_every_service_and_the_docker_app_hears_nothing()
    {
        await using var h = await StoreHost.StartAsync();
        Assert.True((await AddAsync(h, Acme)).Ok);          // the first call pins the owner
        var other = await h.Links.Centre.Kit.AddPersonAsync("second-admin", "admin");
        var id = h.Docker.Sources.Single().Id;
        h.Docker.SourceCalls.Clear();
        Assert.False((await ReadAsync(h, other.Token)).Ok);
        Assert.False((await AddAsync(h, Acme with { Name = "Other" }, other.Token)).Ok);
        Assert.False((await RunAsync(h, other.Token, s => s.GetRequiredService<FetchStoreSource>(), new SourceKeyInput(id))).Ok);
        Assert.False((await RemoveAsync(h, id, true, other.Token)).Ok);
        Assert.Empty(h.Docker.SourceCalls);
        Assert.Single(h.Docker.Sources);
    }

    [Fact]
    public async Task Add_and_remove_need_the_press_and_none_of_the_services_is_a_tool_of_the_AI()
    {
        await using var h = await StoreHost.StartAsync();
        var unpressed = await RunAsync(h, h.Owner, s => s.GetRequiredService<AddStoreSource>(), Acme);
        Assert.Equal(StepUpRule.NeededCode, unpressed.Error?.Code);
        Assert.Equal(StepUpRule.NeededCode, (await RunAsync(h, h.Owner, s => s.GetRequiredService<RemoveStoreSource>(), new SourceRemoveInput(Guid.NewGuid(), true))).Error?.Code);
        Assert.Empty(h.Docker.SourceCalls);
        foreach (var service in new[] { typeof(ReadStoreSources), typeof(AddStoreSource), typeof(FetchStoreSource), typeof(RemoveStoreSource) })
        {
            Assert.False(ToolMarks.IsTool(service), service.Name);
            Assert.NotNull(service.GetCustomAttributes(typeof(NoToolAttribute), false).SingleOrDefault());
        }
    }

    [Fact]
    public async Task A_person_the_docker_app_does_not_know_or_allow_is_told_what_to_do()
    {
        await using var h = await StoreHost.StartAsync();
        foreach (var code in new[] { "unknown_person", "forbidden", "person_required" })
        {
            h.Docker.RefusePerson = code;
            Assert.Equal(code, (await ReadAsync(h)).Value.Problem);
            Assert.Equal("store." + code, (await AddAsync(h, Acme)).Error?.Code);
        }
        // a person who never signed in to any app has no sub: the docker app is not even asked
        h.Docker.RefusePerson = null;
        h.Docker.SourceCalls.Clear();
        await h.Links.Centre.Data.ExecAsync("delete from person_sub where user_id = $1", CancellationToken.None, OldInstall.OwnerId);
        Assert.Equal("unknown_person", (await ReadAsync(h)).Value.Problem);
        Assert.Equal("store.unknown_person", (await AddAsync(h, Acme)).Error?.Code);
        Assert.Empty(h.Docker.SourceCalls);
    }

    [Fact]
    public async Task A_docker_app_without_the_door_has_no_list_and_no_problem()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.SourceDoor = false;
        var view = (await ReadAsync(h)).Value;
        Assert.Null(view.Sources);
        Assert.Null(view.Problem);
    }

    [Theory]
    [InlineData("source_address_not_allowed", "store.source_address_not_allowed")]
    [InlineData("too_many_sources", "store.too_many_sources")]
    [InlineData("source_exists", "store.source_exists")]
    [InlineData("something_new", "store.failed")]
    public async Task Every_refusal_of_an_add_has_its_own_code(string said, string code)
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.RefuseSource = (said, []);
        Assert.Equal(code, (await AddAsync(h, Acme)).Error?.Code);
    }

    [Fact]
    public async Task What_the_docker_app_calls_wrong_is_said_at_its_field_and_JulOS_refuses_only_what_is_no_https_address_or_too_long()
    {
        await using var h = await StoreHost.StartAsync();
        h.Docker.RefuseSource = ("invalid", ["folder", "branch", "nonsense"]);
        var wrong = (await AddAsync(h, Acme)).Error!;
        Assert.Equal(["branch", "folder"], wrong.Fields!.Keys.Order());
        h.Docker.RefuseSource = null;
        h.Docker.SourceCalls.Clear();
        foreach (var (input, field) in new (SourceInput, string)[]
        {
            (Acme with { Url = "http://git.example.com/a" }, "url"), (Acme with { Url = "git@git.example.com:a" }, "url"), (Acme with { Url = "https://git.example.com/" + new string('a', 300) }, "url"),
            (Acme with { Name = "" }, "name"), (Acme with { Name = new string('a', 51) }, "name"), (Acme with { Branch = new string('a', 101) }, "branch"), (Acme with { Folder = new string('a', 201) }, "folder"),
            (Acme with { Token = new string('a', 501) }, "token"), (Acme with { Token = "two words" }, "token"),
        })
            Assert.Contains(field, (await AddAsync(h, input)).Error!.Fields!.Keys);
        Assert.Empty(h.Docker.SourceCalls);
    }

    [Fact]
    public async Task A_source_with_installed_apps_needs_the_confirm_and_a_gone_one_is_said_so()
    {
        await using var h = await StoreHost.StartAsync();
        var added = (await AddAsync(h, Acme)).Value;
        h.Docker.Sources.Single().InUse = true;
        Assert.Equal("store.confirm_needed", (await RemoveAsync(h, added.Id, false)).Error?.Code);
        Assert.Single(h.Docker.Sources);
        Assert.True((await RemoveAsync(h, added.Id, true)).Ok);
        Assert.Empty(h.Docker.Sources);
        Assert.Equal("store.source_gone", (await RemoveAsync(h, added.Id, true)).Error?.Code);
    }

    [Fact]
    public async Task The_token_goes_to_the_docker_app_once_and_stands_in_no_log_no_history_and_no_record()
    {
        var lines = new Lines();
        await using var h = await StoreHost.StartAsync(more: s => s.AddSingleton<ILoggerProvider>(lines));
        var input = Acme with { Token = Token };
        Assert.True((await AddAsync(h, input)).Ok);
        var sent = h.Docker.Requests.Where(r => r.Body.ValueKind == System.Text.Json.JsonValueKind.Object && r.Body.TryGetProperty("token", out _)).ToList();
        Assert.Equal(Token, Assert.Single(sent).Body.GetProperty("token").GetString());
        h.Docker.RefuseSource = ("source_exists", []);
        Assert.False((await AddAsync(h, input)).Ok);
        h.Docker.Reachable = false;
        Assert.False((await AddAsync(h, input)).Ok);
        Assert.DoesNotContain(Token, input.ToString());
        Assert.DoesNotContain(lines.All, line => line.Contains(Token, StringComparison.Ordinal));
        Assert.Equal(0, await h.Links.Centre.Data.ScalarAsync<long>("select count(*) from account_audit where detail like '%' || $1 || '%'", CancellationToken.None, Token));
        // one history line, for the add that worked, with the name and the address
        Assert.Equal("Acme (https://git.example.com/acme/store)", await h.Links.Centre.Data.ScalarAsync<string>("select detail from account_audit where event = 'store.source.add'", CancellationToken.None));
    }

    /// <summary>Every line any logger of the app writes, with its values and the exception.</summary>
    private sealed class Lines : ILoggerProvider
    {
        public readonly ConcurrentQueue<string> All = new();

        public ILogger CreateLogger(string category) => new One(this, category);

        public void Dispose() { }

        private sealed class One(Lines owner, string category) : ILogger
        {
            public IDisposable? BeginScope<T>(T state) where T : notnull => null;

            public bool IsEnabled(LogLevel level) => level != LogLevel.None;

            public void Log<T>(LogLevel level, EventId id, T state, Exception? error, Func<T, Exception?, string> format)
            {
                var text = level + " " + category + " " + format(state, error) + " " + error;
                if (state is IEnumerable<KeyValuePair<string, object?>> pairs) text += " " + string.Join(' ', pairs.Select(p => p.Key + "=" + p.Value));
                owner.All.Enqueue(text);
            }
        }
    }
}
