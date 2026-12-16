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
        var live = new DiagConnection(Guid.NewGuid(), "A", "https://a.example", "a", Now, null);
        Assert.Equal(Health.Ok, DiagnoseRules.Connection(live));
        Assert.Equal(Health.Info, DiagnoseRules.Connection(live with { RevokedAt = Now }));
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
}
