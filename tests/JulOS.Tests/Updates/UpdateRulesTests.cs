using JulOS.Hosts;
using JulOS.Store;
using JulOS.Updates;

namespace JulOS.Tests.Updates;

/// <summary>The pure rules of the updates list (docs/UPDATES-DOOR.md): version order, which updates wait, who sees what, what cannot be started. Nothing here is real (SEC-06).</summary>
public class UpdateRulesTests
{
    private static readonly Guid Alice = Guid.Parse("aaaaaaaa-0000-4000-8000-000000000001"), Bob = Guid.Parse("bbbbbbbb-0000-4000-8000-000000000002");

    [Theory]
    [InlineData("1.0.1-dev.28", "1.0.1-dev.9", 1)]
    [InlineData("1.0.1-dev.9", "1.0.1-dev.28", -1)]
    [InlineData("1.0.1", "1.0.1-dev.28", 1)]
    [InlineData("1.2.0", "1.10.0", -1)]
    [InlineData("v1.2.3", "1.2.3", 0)]
    [InlineData("1.0", "1.0.0", 0)]
    [InlineData("2.0.0+build5", "2.0.0", 0)]
    [InlineData("1.0.0-alpha", "1.0.0-alpha.1", -1)]
    [InlineData("1.0.0-1", "1.0.0-alpha", -1)]
    public void Versions_compare_by_the_semantic_order(string a, string b, int expected) => Assert.Equal(expected, UpdateRules.Compare(a, b));

    [Theory]
    [InlineData("latest", "1.0.0")]
    [InlineData("1.0.0", null)]
    [InlineData("", "1.0.0")]
    [InlineData("1.0.0.0.0", "1.0.0")]
    [InlineData("a b", "1.0.0")]
    public void A_text_that_is_no_version_is_never_compared(string? a, string? b)
    {
        Assert.Null(UpdateRules.Compare(a, b));
        Assert.False(UpdateRules.IsNewer(a, b));
    }

    private static DockerApp App(string id, string version, string? running, bool installed = true, bool foreign = false, bool leftover = false, bool? system = false, bool keeps = true) =>
        new(id, id.ToUpperInvariant(), version, installed, false, "home", false, 0, null, system, Foreign: foreign, Leftover: leftover, RunningVersion: running) { RenewKeeps = keeps };

    [Fact]
    public void Only_an_installed_store_app_with_a_readable_higher_version_waits()
    {
        var items = UpdateRules.WaitingApps([
            App("todo", "1.4.0", "1.3.1"),                       // waits
            App("same", "1.0.0", "1.0.0"),                       // current
            App("older", "1.0.0", "1.1.0"),                      // the running one is newer: nothing to do
            App("untagged", "1.0.0", "latest"),                  // the tag is no version: never a guess
            App("unsaid", "1.0.0", null),                        // the docker app does not say what runs
            App("gone", "2.0.0", "1.0.0", installed: false),
            App("other", "2.0.0", "1.0.0", foreign: true),
            App("rest", "2.0.0", "1.0.0", leftover: true, installed: false),
            App("notes", "0.5.0-dev.3", "0.5.0-dev.2"),
        ]);
        Assert.Equal(["app:todo", "app:notes"], items.Select(i => i.Id));
        var todo = items[0];
        Assert.Equal(("app", "todo", "TODO", "1.3.1", "1.4.0"), (todo.Kind, todo.App, todo.Name, todo.From, todo.To));
        Assert.Equal(("ready", UpdateRules.ServerMachine), (todo.State, todo.Machine));
        Assert.Null(todo.MachineId);
        Assert.True(todo.Restart);
        Assert.False(todo.Security);          // the catalog does not say: not a guess
        Assert.False(todo.System);
    }

    [Fact]
    public void An_app_whose_own_settings_a_renew_would_lose_waits_but_is_never_started()
    {
        var item = Assert.Single(UpdateRules.WaitingApps([App("todo", "1.4.0", "1.3.1", keeps: false)]));
        Assert.Equal(("app:todo", "not_yet"), (item.Id, UpdateRules.StartRefusal(item)));
        Assert.Null(UpdateRules.StartRefusal(Assert.Single(UpdateRules.WaitingApps([App("todo", "1.4.0", "1.3.1")]))));
    }

    [Fact]
    public void JulOS_itself_has_the_kind_julos_and_a_system_app_is_marked_as_one()
    {
        var items = UpdateRules.WaitingApps([App("julos", "1.0.2", "1.0.1", system: true), App("caddy", "2.9.0", "2.8.0", system: true), App("ai", "1.0.0", "0.9.0", system: null)]);
        Assert.Equal(["julos", "app:caddy", "app:ai"], items.Select(i => i.Id));
        Assert.Equal(["julos", "app", "app"], items.Select(i => i.Kind));
        Assert.Equal([true, true, true], items.Select(i => i.System));          // an older docker app that sends no mark: the fixed list of the system apps
        Assert.All(items, i => Assert.Equal("not_yet", UpdateRules.StartRefusal(i)));
    }

    [Fact]
    public void An_agent_waits_when_it_is_old_enough_to_take_the_order_and_behind_the_shipped_file()
    {
        var host = Guid.NewGuid();
        var latest = new AgentFile("0.9.0", "abc", 4096);
        var items = UpdateRules.WaitingAgents([new(host, Alice, "Test Server", "0.7.1"), new(Guid.NewGuid(), Alice, "Old", "0.3.2"), new(Guid.NewGuid(), Bob, "Current", "0.9.0"), new(Guid.NewGuid(), Bob, "Newer", "1.0.0"), new(Guid.NewGuid(), Bob, "Unsaid", null)], latest);
        var one = Assert.Single(items);
        Assert.Equal(("agent:" + host.ToString("D"), "agent", host, "Test Server", "0.7.1", "0.9.0", 4096L, Alice), (one.Id, one.Kind, one.MachineId, one.Machine, one.From, one.To, one.Size, one.UserId));
        Assert.Equal("0.6.0", Assert.Single(UpdateRules.WaitingAgents([new(host, Alice, "x", "0.9.0"), new(host, Alice, "x", "0.7.1"), new(host, Alice, "x", "0.6.0")], latest)).From);          // any agent behind, the oldest named
        Assert.Empty(UpdateRules.WaitingAgents([new(host, Alice, "x", "0.7.1")], null));          // no file shipped: nothing to update to
    }

    private static UpdateItem Item(string kind, Guid? user, string state = "ready", bool system = false) =>
        new(kind + user, kind, null, "m", null, "n", "1", "2", false, true, null, system, state, null, user);

    [Fact]
    public void The_owner_sees_every_item_another_person_only_the_agents_of_their_own_machines()
    {
        var all = new[] { Item("app", null), Item("julos", null), Item("agent", Alice), Item("agent", Bob) };
        Assert.Equal(4, UpdateRules.Visible(all, Guid.NewGuid(), owner: true).Count);
        Assert.Equal([all[2]], UpdateRules.Visible(all, Alice, owner: false));
        Assert.Equal([all[3]], UpdateRules.Visible(all, Bob, owner: false));
        Assert.Empty(UpdateRules.Visible(all, Guid.NewGuid(), owner: false));
        Assert.False(UpdateRules.CanSee(all[0], Alice, false));
        Assert.False(UpdateRules.CanSee(all[1], Alice, false));
    }

    [Fact]
    public void The_tray_counts_the_items_that_wait_and_a_running_one_cannot_be_started_twice()
    {
        Assert.Equal(2, UpdateRules.Count([Item("app", null), Item("agent", Alice), Item("agent", Bob, "running"), Item("agent", Alice, "failed"), Item("app", Alice, "done")]));
        Assert.Null(UpdateRules.StartRefusal(Item("app", null)));
        Assert.Null(UpdateRules.StartRefusal(Item("agent", Alice, "failed")));          // a failed one may be tried again
        Assert.Equal("running", UpdateRules.StartRefusal(Item("agent", Alice, "running")));
        Assert.Equal("not_yet", UpdateRules.StartRefusal(Item("julos", null)));
        Assert.Equal("not_yet", UpdateRules.StartRefusal(Item("app", null, system: true)));
        Assert.Equal("done", UpdateRules.EndNotice("done"));
        Assert.Equal("put_back", UpdateRules.EndNotice("put_back"));
        Assert.Null(UpdateRules.EndNotice("failed"));
    }
}
