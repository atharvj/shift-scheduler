using ShiftScheduler.Optimization;
using ShiftScheduler.Scheduling;

namespace ShiftScheduler.Tests;

public sealed class LockedAssignmentTests
{
    [Fact]
    public void SolverAndGreedyKeepTheLockedMemberEvenWhenAnotherMemberPrefersTheShift()
    {
        var problem = Problem() with { LockedAssignments = [new("sam", "desk", "desk")] };
        var solved = HybridScheduler.Solve(problem, TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.True(solved.Selected.Validation?.IsValid);
        Assert.Equal("sam", Assert.Single(solved.Selected.Assignments).MemberId);
        Assert.Equal("sam", Assert.Single(GreedyScheduler.Solve(problem).Assignments).MemberId);
    }

    [Fact]
    public void ConflictingLocksAreInfeasibleAndExplainHowToRecover()
    {
        var problem = Problem() with { LockedAssignments = [new("sam", "desk", "desk"), new("lee", "desk", "desk")] };
        var solved = HybridScheduler.Solve(problem, TimeSpan.FromSeconds(2), TestContext.Current.CancellationToken);
        Assert.Equal(ScheduleStatus.Infeasible, solved.Selected.Status);
        Assert.Contains(solved.Selected.Diagnostics, issue => issue.Code == "locked_conflict" && issue.Message.Contains("Unlock"));
        Assert.Empty(GreedyScheduler.Solve(problem).Assignments);
    }

    [Fact]
    public void IndependentlyRejectsReplacingAnOtherwiseValidLockedAssignment()
    {
        var problem = Problem() with { LockedAssignments = [new("sam", "desk", "desk")] };
        var validation = ScheduleValidator.Validate(problem, [new("lee", "desk", "desk")]);
        Assert.False(validation.IsValid);
        Assert.Equal("missing_lock", Assert.Single(validation.Issues).Code);
    }

    private static SchedulingProblem Problem()
    {
        var begins = new DateTimeOffset(2030, 2, 11, 9, 0, 0, TimeSpan.Zero);
        var window = new TimeWindow(begins, begins.AddHours(2));
        return new(
            [new("sam", ["desk"], [window]), new("lee", ["desk"], [window], new Dictionary<string, int> { ["desk"] = 3 })],
            [new("desk", begins, begins.AddHours(1), [new("desk", 1)])]);
    }
}
