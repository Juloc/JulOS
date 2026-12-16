using JulOS.Diagnose;
using JulOS.Errors;

namespace JulOS.Tests.Diagnose;

/// <summary>The pure rules of the diagnose page: how a group of errors is told (new, rare, fixed), the order, the counts of the head and the version compare. No database, no clock but the one given.</summary>
public class DiagnoseRulesTests
{
    private static readonly DateTimeOffset Now = new(2026, 12, 16, 8, 12, 0, TimeSpan.Zero);

    private static DiagErrorGroup Group(string fp, long count, TimeSpan lastAgo) => new(Guid.Empty, "App",
        new ErrorGroup(fp, "exception", "System.Exception", null, null, null, [], "1.0.0", "2.0.1", Now - lastAgo - TimeSpan.FromDays(1), Now - lastAgo, count));

    [Theory]
    [InlineData(14, 2, ErrorState.New)]          // seen often, today
    [InlineData(5, 0, ErrorState.New)]          // the edge: five is no longer rare
    [InlineData(4, 0, ErrorState.Rare)]
    [InlineData(3, 20, ErrorState.Rare)]          // seen yesterday, only three times
    [InlineData(1, 6 * 24, ErrorState.Fixed)]          // not seen for six days
    [InlineData(99, 3 * 24, ErrorState.Fixed)]          // the edge: three days without a sighting is fixed, however often it was seen before
    [InlineData(99, 3 * 24 - 1, ErrorState.New)]
    public void A_group_is_new_rare_or_fixed(int count, int hoursAgo, ErrorState expected) =>
        Assert.Equal(expected, DiagnoseRules.StateOf(Now - TimeSpan.FromHours(hoursAgo), count, Now));

    [Fact]
    public void Only_new_and_rare_groups_count_and_a_fixed_one_is_information()
    {
        Assert.Equal(Health.Fail, DiagnoseRules.HealthOf(ErrorState.New));
        Assert.Equal(Health.Warn, DiagnoseRules.HealthOf(ErrorState.Rare));
        Assert.Equal(Health.Info, DiagnoseRules.HealthOf(ErrorState.Fixed));
    }

    [Fact]
    public void The_groups_are_grouped_new_then_rare_then_fixed_and_the_newest_sighting_comes_first_in_each()
    {
        var order = DiagnoseRules.Order([Group("f1", 1, TimeSpan.FromDays(6)), Group("r1", 2, TimeSpan.FromHours(30)), Group("n1", 14, TimeSpan.FromHours(9)), Group("n2", 9, TimeSpan.FromHours(2)), Group("r2", 3, TimeSpan.FromHours(5))], Now);
        Assert.Equal(["n2", "n1", "r2", "r1", "f1"], order.Select(g => g.Group.Fingerprint));
    }

    [Fact]
    public void The_head_counts_ok_needs_and_broken_lines_and_the_worst_one_names_the_whole_state()
    {
        var t = DiagnoseRules.Count([Health.Ok, Health.Ok, Health.Warn, Health.Fail, Health.Info, Health.Info]);
        Assert.Equal(new DiagnoseRules.Tally(2, 1, 1), t);
        Assert.Equal(2, t.Needs);
        Assert.Equal(Health.Fail, t.Overall);
        Assert.Equal(Health.Warn, DiagnoseRules.Count([Health.Ok, Health.Warn]).Overall);
        Assert.Equal(Health.Ok, DiagnoseRules.Count([Health.Ok, Health.Info]).Overall);
        Assert.Equal(0, DiagnoseRules.Count([]).Needs);
    }

    [Fact]
    public void The_lines_of_the_backup_and_of_a_link_have_one_health_each()
    {
        Assert.Equal(Health.Ok, DiagnoseRules.LastBackup(true, true));
        Assert.Equal(Health.Fail, DiagnoseRules.LastBackup(true, false));
        Assert.Equal(Health.Warn, DiagnoseRules.LastBackup(true, null));
        Assert.Equal(Health.Info, DiagnoseRules.LastBackup(false, null));
        Assert.Equal(Health.Info, DiagnoseRules.Restore(null));
        Assert.Equal(Health.Fail, DiagnoseRules.Restore(false));
        Assert.Equal(Health.Ok, DiagnoseRules.Schedule(true));
        Assert.Equal(Health.Warn, DiagnoseRules.Schedule(false));
        Assert.Equal(Health.Ok, DiagnoseRules.Connection(LinkState.Live));
        Assert.Equal(Health.Warn, DiagnoseRules.Connection(LinkState.Silent));
        Assert.Equal(Health.Warn, DiagnoseRules.Connection(LinkState.Cut));
        Assert.Equal(Health.Info, DiagnoseRules.Connection(LinkState.Replaced));
        Assert.Equal(Health.Warn, DiagnoseRules.RecoveryKey(true));
        Assert.Equal(Health.Ok, DiagnoseRules.RecoveryKey(false));
    }

    private static readonly IReadOnlySet<string> NoneSilent = new HashSet<string>();

    [Fact]
    public void A_link_taken_back_is_replaced_by_a_live_one_of_the_same_app_else_cut()
    {
        var oldAi = new DiagConnection(Guid.NewGuid(), "KI", "https://ai-old.example", "ai", Now.AddDays(-3), Now.AddHours(-2));
        var newAi = new DiagConnection(Guid.NewGuid(), "KI", "https://ai.example", "ai", Now.AddHours(-1), null);
        var cut = new DiagConnection(Guid.NewGuid(), "Notes", "https://notes.example", "notes", Now.AddDays(-5), Now.AddDays(-1));
        var all = new[] { oldAi, newAi, cut };
        Assert.Equal(LinkState.Replaced, DiagnoseRules.StateOf(oldAi, all, NoneSilent));
        Assert.Equal(LinkState.Live, DiagnoseRules.StateOf(newAi, all, NoneSilent));
        Assert.Equal(LinkState.Cut, DiagnoseRules.StateOf(cut, all, NoneSilent));
        Assert.False(DiagnoseRules.Removable(LinkState.Live));
        Assert.True(DiagnoseRules.Removable(LinkState.Replaced));
        Assert.True(DiagnoseRules.Removable(LinkState.Cut));
    }

    [Fact]
    public void Without_a_store_id_the_same_name_or_address_is_the_same_app_and_an_older_live_twin_is_a_leftover()
    {
        var older = new DiagConnection(Guid.NewGuid(), "Files", "https://files-a.example", null, Now.AddDays(-5), null);
        var newer = new DiagConnection(Guid.NewGuid(), "files ", "https://files-b.example", null, Now.AddDays(-1), null);
        var other = new DiagConnection(Guid.NewGuid(), "Files (test)", "https://files-test.example", null, Now.AddDays(-6), null);
        var all = new[] { older, newer, other };
        Assert.Equal(LinkState.Replaced, DiagnoseRules.StateOf(older, all, NoneSilent));
        Assert.Equal(LinkState.Live, DiagnoseRules.StateOf(newer, all, NoneSilent));
        Assert.Equal(LinkState.Live, DiagnoseRules.StateOf(other, all, NoneSilent));
        // different store ids are different apps, whatever their names say
        var a = new DiagConnection(Guid.NewGuid(), "Same", "https://x.example", "x", Now.AddDays(-2), Now.AddDays(-1));
        var b = new DiagConnection(Guid.NewGuid(), "Same", "https://y.example", "y", Now, null);
        Assert.Equal(LinkState.Cut, DiagnoseRules.StateOf(a, [a, b], NoneSilent));
    }

    [Fact]
    public void A_live_link_whose_app_does_not_answer_is_silent_and_the_order_puts_live_first_and_leftovers_last()
    {
        var live = new DiagConnection(Guid.NewGuid(), "Zeta", "https://z.example", "z", Now.AddDays(-1), null);
        var silent = new DiagConnection(Guid.NewGuid(), "Files", "https://files.example", "files", Now.AddDays(-2), null);
        var oldAi = new DiagConnection(Guid.NewGuid(), "KI", "https://ai-old.example", "ai", Now.AddDays(-3), Now.AddHours(-2));
        var newAi = new DiagConnection(Guid.NewGuid(), "KI", "https://ai.example", "ai", Now.AddHours(-1), null);
        var cut = new DiagConnection(Guid.NewGuid(), "Notes", "https://notes.example", "notes", Now.AddDays(-5), Now.AddDays(-1));
        var quiet = new HashSet<string>(StringComparer.OrdinalIgnoreCase) { "https://FILES.example" };
        var order = DiagnoseRules.Order([oldAi, cut, silent, live, newAi], quiet);
        Assert.Equal(["KI", "Zeta", "Files", "Notes", "KI"], order.Select(o => o.Link.Name));
        Assert.Equal([LinkState.Live, LinkState.Live, LinkState.Silent, LinkState.Cut, LinkState.Replaced], order.Select(o => o.State));
        Assert.Equal(2, DiagnoseRules.Count(order.Select(o => DiagnoseRules.Connection(o.State))).Warn);
    }

    [Theory]
    [InlineData("1.4.1", "1.4.2", true)]
    [InlineData("1.4.2", "1.4.2", false)]
    [InlineData("1.5.0", "1.4.2", false)]
    [InlineData("2.0.1-dev.9", "2.0.1", true)]
    [InlineData("nonsense", "1.4.2", null)]
    [InlineData(null, "1.4.2", null)]
    [InlineData("1.4.2", null, null)]
    public void A_running_version_is_outdated_only_when_both_are_versions_and_the_catalog_is_newer(string? running, string? catalog, bool? expected) =>
        Assert.Equal(expected, DiagnoseRules.Outdated(running, catalog));

    [Fact]
    public void The_proxy_card_takes_caddys_status_widget_by_its_origin_and_nothing_of_another_app()
    {
        var other = new Base.Ui.WidgetEntry("files", "Files", "status", "Status", ["2x1"], "https://files.example.com/widgets/status");
        var first = new Base.Ui.WidgetEntry("caddy", "Caddy", "traffic", "Traffic", ["2x1"], "https://caddy.example.com/widgets/traffic");
        var status = new Base.Ui.WidgetEntry("caddy", "Caddy", "status", "Proxy status", ["1x1", "2x1"], "https://caddy.example.com/widgets/status");
        Assert.Same(status, DiagnosePage.CaddyWidget("https://caddy.example.com", [other, first, status]));
        Assert.Same(first, DiagnosePage.CaddyWidget("https://caddy.example.com/", [other, first]));
        Assert.Null(DiagnosePage.CaddyWidget("https://caddy.example.com", [other]));
        Assert.Null(DiagnosePage.CaddyWidget(null, [other, status]));
    }
}
