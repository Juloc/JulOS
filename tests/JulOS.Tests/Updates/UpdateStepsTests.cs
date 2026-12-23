using JulOS.Store;
using JulOS.Updates;

namespace JulOS.Tests.Updates;

/// <summary>How what the docker app's job says (and what an agent does) becomes the five fixed steps: lines known in advance, partial where the source says less, and never a "done" the source did not say.</summary>
public class UpdateStepsTests
{
    private static readonly DateTimeOffset T0 = DateTimeOffset.Parse("2026-12-22T10:00:00Z");

    private static DockerJob Job(string? outcome, params (string Key, string State)[] steps) =>
        new("j1", "reinstall", "todo", true, [.. steps.Select(s => new DockerStep(s.Key, s.State, null))], outcome, null, null, [], null, null);

    private static string[] States(UpdateProgress p) => [.. p.Steps.Select(s => s.State)];

    [Fact]
    public void There_are_always_the_five_steps_in_one_order_with_lines_known_in_advance()
    {
        Assert.Equal(["backup", "download", "install", "restart", "check"], UpdateSteps.Keys);
        foreach (var kind in new[] { "app", "agent" })
        {
            var waiting = UpdateSteps.Waiting(kind);
            Assert.Equal(UpdateSteps.Keys, waiting.Select(s => s.Key));
            Assert.All(waiting, s => { Assert.Equal("wait", s.State); Assert.NotEmpty(s.Lines); Assert.All(s.Lines, l => { Assert.Equal("wait", l.State); Assert.False(string.IsNullOrWhiteSpace(l.Text)); }); });
        }
        var started = UpdateSteps.Starting("app", T0);
        Assert.Equal(["running", "wait", "wait", "wait", "wait"], started.Select(s => s.State));
        Assert.Equal(["running", "wait"], started[0].Lines.Select(l => l.State));          // partial: the first line runs
    }

    [Fact]
    public void A_job_at_its_stack_step_has_the_steps_before_done_and_that_one_running()
    {
        var p = UpdateSteps.FromDocker(Job(null, ("catalog", "done"), ("stack", "run"), ("start", "wait"), ("address", "wait")), null, T0);
        Assert.Equal(["done", "done", "running", "wait", "wait"], States(p));
        Assert.Equal(("running", (string?)null), (p.State, p.Outcome));
        Assert.Equal(0.5, UpdateSteps.Fraction(p.Steps));          // two done and one running of five
        Assert.Equal(["running", "wait"], p.Steps[2].Lines.Select(l => l.State));
    }

    [Fact]
    public void The_numeric_states_of_the_docker_app_are_read_too_and_a_new_job_shows_only_the_simulated_backup()
    {
        Assert.Equal(["running", "wait", "wait", "wait", "wait"], States(UpdateSteps.FromDocker(Job(null, ("catalog", "wait"), ("stack", "wait"), ("start", "wait"), ("address", "wait")), null, T0)));
        Assert.Equal(["running", "wait", "wait", "wait", "wait"], States(UpdateSteps.FromDocker(Job(null), null, T0)));          // no step listed yet
        Assert.Equal(["done", "running", "wait", "wait", "wait"], States(UpdateSteps.FromDocker(Job(null, ("catalog", "run")), null, T0)));
    }

    [Fact]
    public void Every_step_done_without_an_outcome_is_still_not_done_at_the_check()
    {
        var p = UpdateSteps.FromDocker(Job(null, ("catalog", "done"), ("stack", "done"), ("start", "done"), ("address", "done")), null, T0);
        Assert.Equal(["done", "done", "done", "done", "running"], States(p));
        Assert.Equal("running", p.State);
        Assert.Null(p.Outcome);
    }

    [Theory]
    [InlineData("ok")]
    [InlineData("ok_no_address")]
    [InlineData("ok_address_pending")]
    public void An_outcome_that_says_the_app_runs_is_the_only_way_to_all_done(string outcome)
    {
        var p = UpdateSteps.FromDocker(Job(outcome, ("catalog", "done"), ("stack", "done"), ("start", "done"), ("address", "skipped")), null, T0);
        Assert.Equal(["done", "done", "done", "done", "done"], States(p));
        Assert.Equal(("done", "ok"), (p.State, p.Outcome));
        Assert.Equal(1.0, UpdateSteps.Fraction(p.Steps));
        Assert.All(p.Steps.SelectMany(s => s.Lines), l => Assert.Equal("done", l.State));
    }

    [Fact]
    public void A_skipped_step_waits_until_the_outcome_says_it_worked()
    {
        var p = UpdateSteps.FromDocker(Job(null, ("catalog", "done"), ("stack", "done"), ("start", "done"), ("address", "skipped")), null, T0);
        Assert.Equal("wait", p.Steps[4].State);
    }

    [Fact]
    public void A_rolled_back_update_is_put_back_and_the_step_that_ran_failed()
    {
        var p = UpdateSteps.FromDocker(Job("rolled_back", ("catalog", "done"), ("stack", "done"), ("start", "run"), ("address", "wait")), null, T0);
        Assert.Equal(["done", "done", "done", "failed", "wait"], States(p));
        Assert.Equal(("put_back", "rolled_back"), (p.State, p.Outcome));
    }

    [Fact]
    public void Any_other_outcome_is_a_failure_and_the_first_step_not_done_failed_when_the_job_names_none()
    {
        var p = UpdateSteps.FromDocker(Job("not_running", ("catalog", "done"), ("stack", "done"), ("start", "wait"), ("address", "wait")), null, T0);
        Assert.Equal(["done", "done", "done", "failed", "wait"], States(p));
        Assert.Equal(("failed", "not_running"), (p.State, p.Outcome));
        Assert.Equal("failed", UpdateSteps.FromDocker(Job("A text with spaces!", ("catalog", "failed")), null, T0).Outcome);          // never a text of the other server
        Assert.Equal(["done", "failed", "wait", "wait", "wait"], States(UpdateSteps.FromDocker(Job("catalog_unavailable", ("catalog", "failed")), null, T0)));
    }

    [Fact]
    public void The_times_of_a_step_are_the_first_time_it_was_seen_and_stay()
    {
        var first = UpdateSteps.FromDocker(Job(null, ("catalog", "run")), null, T0);
        Assert.Equal(T0, first.Steps[1].StartedAt);
        Assert.Null(first.Steps[1].EndedAt);
        var later = UpdateSteps.FromDocker(Job(null, ("catalog", "done"), ("stack", "run")), first.Steps, T0.AddSeconds(30));
        Assert.Equal(T0, later.Steps[1].StartedAt);
        Assert.Equal(T0.AddSeconds(30), later.Steps[1].EndedAt);
        Assert.Equal(T0.AddSeconds(30), later.Steps[2].StartedAt);
        Assert.Null(later.Steps[3].StartedAt);
    }

    [Fact]
    public void A_job_the_docker_app_lost_or_that_never_ended_fails_where_it_stood()
    {
        var running = UpdateSteps.FromDocker(Job(null, ("catalog", "done"), ("stack", "run")), null, T0).Steps;
        var lost = UpdateSteps.Gave("app", running, "lost", T0.AddHours(1));
        Assert.Equal(["done", "done", "failed", "wait", "wait"], lost.Steps.Select(s => s.State));
        Assert.Equal(("failed", "lost"), (lost.State, lost.Outcome));
    }

    [Fact]
    public void An_agent_update_is_done_only_when_the_agent_is_back_with_the_version()
    {
        var ordered = UpdateSteps.FromAgent(UpdateSteps.AgentPhase.Ordered, null, T0);
        Assert.Equal(["done", "done", "done", "running", "wait"], States(ordered));
        Assert.Equal(("running", (string?)null), (ordered.State, ordered.Outcome));
        var back = UpdateSteps.FromAgent(UpdateSteps.AgentPhase.Reconnected, ordered.Steps, T0.AddSeconds(20));
        Assert.Equal(["done", "done", "done", "done", "done"], States(back));
        Assert.Equal(("done", "ok"), (back.State, back.Outcome));
        Assert.Equal(T0, back.Steps[3].StartedAt);
        var lost = UpdateSteps.FromAgent(UpdateSteps.AgentPhase.NoReconnect, ordered.Steps, T0.AddMinutes(4));
        Assert.Equal(["done", "done", "done", "failed", "wait"], States(lost));
        Assert.Equal(("failed", "no_reconnect"), (lost.State, lost.Outcome));
    }

    [Fact]
    public void The_steps_survive_their_JSON()
    {
        var p = UpdateSteps.FromDocker(Job(null, ("catalog", "done"), ("stack", "run")), null, T0);
        var back = UpdateStore.StepsOf(UpdateStore.StepsJson(p.Steps));
        Assert.Equal(p.Steps.Select(s => (s.Key, s.State, s.StartedAt, s.EndedAt)), back.Select(s => (s.Key, s.State, s.StartedAt, s.EndedAt)));
        Assert.Equal(p.Steps.SelectMany(s => s.Lines), back.SelectMany(s => s.Lines));
        Assert.Empty(UpdateStore.StepsOf("not json"));
    }
}
