using ShiftScheduler.Optimization;
using ShiftScheduler.Optimization.Capacity;
using ShiftScheduler.Scheduling;

namespace ShiftScheduler.Tests;

public sealed class CapacityTests
{
    [Fact]
    public void PairedSeedsProduceTheSameTrialsAndHeadcountPreservesExistingDraws()
    {
        var settings = CapacityStudy.Example();
        var scenario = settings.Scenarios[0];
        var study = settings with { Trials = 2, Scenarios = [scenario, scenario with { Name = "Expanded", Headcount = 14 }] };
        var a = CapacitySimulator.Run(study, TestContext.Current.CancellationToken);
        var b = CapacitySimulator.Run(study, TestContext.Current.CancellationToken);
        Assert.Equal(a.Rows.ToArray(), b.Rows.ToArray());
        Assert.Equal(a.Summary.ToArray(), b.Summary.ToArray());
        Assert.Equal(12, a.Rows.Count);
        foreach (var batch in a.Rows.GroupBy(row => (row.Scenario, row.Trial)))
            Assert.Single(batch.Select(row => row.DemandPositions).Distinct());
        var small = CapacitySimulator.Generate(scenario, study.Seed, 1).Forecast.Members;
        var large = CapacitySimulator.Generate(study.Scenarios[1], study.Seed, 1).Forecast.Members;
        Assert.Equal(small.Select(m => m.Availability.ToArray()), large.Take(small.Count).Select(m => m.Availability.ToArray()));
    }

    [Theory]
    [InlineData(0, 0)]
    [InlineData(100, 100)]
    public void ZeroUsableAvailabilityProducesMeasuredShortages(int availability, int absence)
    {
        var settings = CapacityStudy.Example();
        var scenario = settings.Scenarios[0] with { AvailabilityPercent = availability, AbsencePercent = absence };
        var report = CapacitySimulator.Run(settings with { Trials = 1, Scenarios = [scenario] }, TestContext.Current.CancellationToken);
        Assert.All(report.Rows, row =>
        {
            Assert.Equal(0, row.FilledPositions);
            Assert.Equal(0, row.AvailableHours);
            Assert.Equal(0m, row.LaborCost);
            Assert.Equal(10, row.ShortWaves);
            Assert.Equal(row.DemandPositions, row.GeneralShortage + row.LeadShortage);
        });
        Assert.All(report.Summary, row => Assert.Null(row.Utilization));
    }

    [Fact]
    public void KnownWeekPaysTheOvertimeRateAndCreditsAbsenceReplacement()
    {
        var start = DateTimeOffset.UnixEpoch;
        var first = new Shift("first", start, start.AddHours(4), [new("general", 1)]);
        var second = new Shift("second", start.AddHours(4), start.AddHours(8), [new("lead", 1)]);
        var problem = new SchedulingProblem(
            [new("absent", ["general"], [], MaximumMinutes: 480),
                new("present", ["general", "lead"], [new(start, start.AddHours(8))], MaximumMinutes: 480)],
            [first, second]);
        var settings = CapacityStudy.Example();
        var row = CapacitySimulator.Evaluate(settings, settings.Scenarios[0] with { RegularHours = 4 }, 1, "Test",
            problem, [new("absent", first.Id, "general"), new("present", second.Id, "lead")], "Not run");
        Assert.Equal(2, row.FilledPositions);
        Assert.Equal(8, row.AvailableHours);
        Assert.Equal(4, row.LeadRegularHours);
        Assert.Equal(4, row.LeadOvertimeHours);
        Assert.Equal(290m, row.LaborCost);
        Assert.Equal(174m, row.OvertimeCost);
        Assert.Equal(1, row.LostAssignments);
        Assert.Equal(1, row.RecoveredAssignments);
        Assert.Equal(8, row.FairnessRangeHours);
    }

    [Fact]
    public void PartialSchedulesKeepWorkingHourAndOverstaffingConstraints()
    {
        var start = DateTimeOffset.UnixEpoch;
        var problem = new SchedulingProblem([new("one", ["general"], [new(start, start.AddHours(8))], MaximumMinutes: 240)],
            [new("first", start, start.AddHours(4), [new("general", 1)]),
                new("second", start.AddHours(4), start.AddHours(8), [new("general", 1)])]);
        var greedy = GreedyScheduler.Solve(problem);
        Assert.Equal(ScheduleStatus.Incomplete, greedy.Status);
        var solved = CpSatScheduler.SolveCapacity(problem, TimeSpan.FromSeconds(3), greedy.Assignments, TestContext.Current.CancellationToken);
        var assignment = Assert.Single(solved.Assignments);
        Assert.True(ScheduleValidator.ValidateCapacity(problem, [assignment]).IsValid);
        Assert.False(ScheduleValidator.Validate(problem, [assignment]).IsValid);
        Assert.Contains(ScheduleValidator.ValidateCapacity(problem,
            [new("one", "first", "general"), new("one", "second", "general")]).Issues, issue => issue.Code == "member_capacity");
        Assert.Equal(ScheduleStatus.Infeasible, CpSatScheduler.Solve(problem).Status);
    }

    [Fact]
    public void InvalidScenarioNamesAndLimitsAreRejected()
    {
        var study = CapacityStudy.Example();
        Assert.NotNull((study with { Trials = 301 }).Validate());
        Assert.NotNull((study with { Scenarios = [study.Scenarios[0] with { Name = "=formula" }] }).Validate());
        Assert.Throws<ArgumentException>(() => CapacitySimulator.Run(study with { Scenarios = [] }, TestContext.Current.CancellationToken));
    }
}
