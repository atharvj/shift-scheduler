using System.Text.Json;
using ShiftScheduler.Optimization;
using ShiftScheduler.Scheduling;

namespace ShiftScheduler.Tests;

public sealed class HybridTests
{
    [Fact]
    public void UnknownNativeResultKeepsValidatedGreedyWithoutClaimingOptimality()
    {
        var problem = Example("event");
        var greedy = GreedyScheduler.Solve(problem);
        var result = HybridScheduler.Select(greedy, new(ScheduleStatus.Unknown, [], []));

        Assert.Equal(ScheduleStatus.Unknown, result.SolverStatus);
        Assert.Equal(ScheduleStatus.Feasible, result.Selected.Status);
        Assert.Equal(SolutionSource.Greedy, result.Source);
        Assert.False(result.ProvenOptimal);
        Assert.True(ScheduleValidator.Validate(problem, result.Selected.Assignments).IsValid);
    }

    [Fact]
    public void UnknownNativeResultDoesNotPromoteIncompleteGreedy()
    {
        var greedy = GreedyScheduler.Solve(Example("greedy-trap"));
        var result = HybridScheduler.Select(greedy, new(ScheduleStatus.Unknown, [], []));

        Assert.Equal(SolutionSource.None, result.Source);
        Assert.Equal(ScheduleStatus.Unknown, result.Selected.Status);
        Assert.Empty(result.Selected.Assignments);
    }

    [Fact]
    public void CompleteHintAllowsProofAndHybridSolvesGreedyTrapWithoutHint()
    {
        foreach (var example in new[] { "event", "greedy-trap" })
        {
            var problem = Example(example);
            var result = HybridScheduler.Solve(problem, TimeSpan.FromSeconds(3), TestContext.Current.CancellationToken);

            Assert.Equal(SolutionSource.CpSat, result.Source);
            Assert.Equal(ScheduleStatus.Optimal, result.SolverStatus);
            Assert.True(result.ProvenOptimal);
            Assert.True(ScheduleValidator.Validate(problem, result.Selected.Assignments).IsValid);
        }
    }

    [Fact]
    public void BetterGreedyIncumbentBeatsAFeasibleSolverCandidate()
    {
        var problem = Example("event");
        var greedy = GreedyScheduler.Solve(problem);
        var lessPreferred = new Assignment[] { new("alex", "open", "setup"), new("blair", "open", "check-in"), new("alex", "close", "check-in") };
        var validation = ScheduleValidator.Validate(problem, lessPreferred);
        Assert.True(validation.IsValid);
        var result = HybridScheduler.Select(greedy, new(ScheduleStatus.Feasible, lessPreferred, [], validation));

        Assert.Equal(SolutionSource.Greedy, result.Source);
        Assert.Equal(ScheduleStatus.Feasible, result.SolverStatus);
        Assert.Equal(greedy.Assignments, result.Selected.Assignments);
    }

    private static SchedulingProblem Example(string name) =>
        JsonSerializer.Deserialize<SchedulingProblem>(File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", name + ".json")),
            ScheduleJson.Options)!;
}
