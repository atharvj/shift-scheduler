using System.Text.Json;
using ShiftScheduler.Optimization;
using ShiftScheduler.Scheduling;

namespace ShiftScheduler.Tests;

public sealed class SchedulerTests
{
    [Fact]
    public void CpSatCoversMultipleRolesAndMatchesTheExhaustiveOptimum()
    {
        var problem = Example<SchedulingProblem>("event");
        var result = CpSatScheduler.Solve(problem);

        Assert.Equal(ScheduleStatus.Optimal, result.Status);
        var validation = Assert.IsType<ScheduleValidation>(result.Validation);
        Assert.True(validation.IsValid);
        Assert.Equal(3, validation.Quality!.FilledPositions);
        Assert.Equal(0, validation.Quality.WorkloadRangeMinutes);
        Assert.Equal(9, validation.Quality.PreferencePoints);
        Assert.NotNull(result.Solver);
        Assert.Equal(ExhaustiveObjective(problem), result.Solver.ObjectiveValue);
        Assert.Equal(result.Solver.ObjectiveValue, result.Solver.BestObjectiveBound);
    }

    [Fact]
    public void CpSatBalancesElapsedMinutesWhenPreferencesFavorOneMember()
    {
        var start = DateTimeOffset.Parse("2027-02-06T08:00:00Z");
        var shifts = new[]
        {
            new Shift("long", start, start.AddHours(2), [new("desk", 1)]),
            new Shift("short-a", start.AddHours(2), start.AddHours(3), [new("desk", 1)]),
            new Shift("short-b", start.AddHours(3), start.AddHours(4), [new("desk", 1)])
        };
        var availability = new TimeWindow(start, start.AddHours(4));
        var problem = new SchedulingProblem(
            [
                new("a", ["desk"], [availability], new Dictionary<string, int> { ["long"] = 3, ["short-a"] = 3, ["short-b"] = 3 }),
                new("b", ["desk"], [availability])
            ],
            shifts);

        var result = CpSatScheduler.Solve(problem);

        Assert.Equal(ScheduleStatus.Optimal, result.Status);
        Assert.True(result.Validation!.IsValid);
        Assert.Equal(0, result.Validation.Quality!.WorkloadRangeMinutes);
        Assert.Equal(6, result.Validation.Quality.PreferencePoints);
        Assert.Equal(ExhaustiveObjective(problem), result.Solver!.ObjectiveValue);
    }

    [Theory]
    [InlineData("short-staffed", "qualified_staff_shortage")]
    [InlineData("overlap", "simultaneous_staff_shortage")]
    public void CpSatProvesInfeasibilityAndReportsTheBottleneck(string example, string issue)
    {
        var result = CpSatScheduler.Solve(Example<SchedulingProblem>(example));

        Assert.Equal(ScheduleStatus.Infeasible, result.Status);
        Assert.Empty(result.Assignments);
        Assert.Contains(result.Diagnostics, diagnostic => diagnostic.Code == issue);
        Assert.NotNull(result.Solver);
        Assert.Null(result.Solver.ObjectiveValue);
    }

    [Fact]
    public void CpSatProvesCombinedInfeasibilityWithoutInventingASpecificBottleneck()
    {
        var start = DateTimeOffset.Parse("2027-02-06T08:00:00Z");
        var end = start.AddHours(1);
        var problem = new SchedulingProblem(
            [new("a", ["x", "y"], [new(start, end)]), new("b", ["z"], [new(start, end)]),
                new("c", ["z"], [new(start, end)])],
            [new("work", start, end, [new("x", 1), new("y", 1), new("z", 1)])]);

        var result = CpSatScheduler.Solve(problem);

        Assert.Equal(ScheduleStatus.Infeasible, result.Status);
        Assert.Equal("combined_constraints", Assert.Single(result.Diagnostics).Code);
    }

    [Fact]
    public void GreedyCanMissACompleteScheduleThatCpSatFinds()
    {
        var problem = Example<SchedulingProblem>("greedy-trap");
        var greedy = GreedyScheduler.Solve(problem);
        var optimized = CpSatScheduler.Solve(problem);

        Assert.Equal(ScheduleStatus.Incomplete, greedy.Status);
        Assert.Equal(2, greedy.Validation!.Quality!.FilledPositions);
        Assert.All(greedy.Validation.Issues, issue => Assert.Equal("staffing_coverage", issue.Code));
        Assert.Equal(ScheduleStatus.Optimal, optimized.Status);
        Assert.True(optimized.Validation!.IsValid);
        Assert.Equal(3, optimized.Assignments.Count);
    }

    [Fact]
    public void BothAlgorithmsAllowTouchingIntervalsAcrossAnOvernightOffsetChange()
    {
        var start = DateTimeOffset.Parse("2027-11-06T23:30:00-05:00");
        var boundary = DateTimeOffset.Parse("2027-11-07T01:30:00-05:00");
        var end = DateTimeOffset.Parse("2027-11-07T01:30:00-06:00");
        var problem = new SchedulingProblem(
            [new("a", ["desk"], [new(start, start.AddHours(1)), new(start.AddHours(1), end)])],
            [
                new("overnight", start, boundary.ToUniversalTime(), [new("desk", 1)]),
                new("fall-back", boundary, end, [new("desk", 1)])
            ]);

        Assert.Equal(120, problem.Shifts[0].DurationMinutes);
        Assert.Equal(60, problem.Shifts[1].DurationMinutes);
        Assert.True(CpSatScheduler.Solve(problem).Validation!.IsValid);
        Assert.True(GreedyScheduler.Solve(problem).Validation!.IsValid);
    }

    [Fact]
    public void AnAvailabilityGapCannotBeBridged()
    {
        var start = DateTimeOffset.Parse("2027-02-06T08:00:00Z");
        var end = start.AddHours(1);
        var problem = new SchedulingProblem(
            [new("a", ["desk"], [new(start, start.AddMinutes(29)), new(start.AddMinutes(30), end)])],
            [new("shift", start, end, [new("desk", 1)])]);

        Assert.Equal(ScheduleStatus.Infeasible, CpSatScheduler.Solve(problem).Status);
        var validation = ScheduleValidator.Validate(problem, [new("a", "shift", "desk")]);
        Assert.Contains(validation.Issues, issue => issue.Code == "member_unavailable");
    }

    [Fact]
    public void ValidatorRejectsAssignmentsEvenWithEveryRoleListed()
    {
        var problem = Example<SchedulingProblem>("event");
        var assignments = Example<Assignment[]>("invalid-assignments");

        var validation = ScheduleValidator.Validate(problem, assignments);

        Assert.False(validation.IsValid);
        Assert.Contains(validation.Issues, issue => issue.Code == "overlap");
        Assert.Contains(validation.Issues, issue => issue.Code == "role_eligibility");
        Assert.Contains(validation.Issues, issue => issue.Code == "staffing_coverage");
    }

    [Fact]
    public void ValidatorRejectsOverstaffingDuplicatesAndUnknownMembers()
    {
        var problem = Example<SchedulingProblem>("event");
        var assignments = new Assignment[]
        {
            new("alex", "open", "check-in"),
            new("alex", "open", "check-in"),
            new("casey", "open", "setup"),
            new("blair", "open", "check-in"),
            new("unknown", "close", "check-in"),
            new("alex", "close", "check-in")
        };

        var validation = ScheduleValidator.Validate(problem, assignments);

        Assert.False(validation.IsValid);
        Assert.Contains(validation.Issues, issue => issue.Code == "duplicate_assignment");
        Assert.Contains(validation.Issues, issue => issue.Code == "assignment_reference");
        Assert.Contains(validation.Issues, issue => issue.Code == "staffing_coverage" && issue.Message.Contains("2 assigned"));
    }

    [Fact]
    public void TinyNativeTimeLimitIsUnknownInsteadOfInfeasible()
    {
        var result = CpSatScheduler.Solve(Example<SchedulingProblem>("greedy-trap"), TimeSpan.FromTicks(1));

        Assert.Equal(ScheduleStatus.Unknown, result.Status);
        Assert.Empty(result.Assignments);
        Assert.Equal("no_solution_within_limit", Assert.Single(result.Diagnostics).Code);
        Assert.NotNull(result.Solver);
    }

    [Fact]
    public void InvalidProblemIsRejectedBeforeNativeSearch()
    {
        var problem = Example<SchedulingProblem>("event");
        var shift = problem.Shifts[0];
        var invalid = problem with { Shifts = [shift with { End = shift.Start, Requirements = [new("desk", 0)] }] };

        var result = CpSatScheduler.Solve(invalid);

        Assert.Equal(ScheduleStatus.InvalidInput, result.Status);
        Assert.Contains(result.Diagnostics, issue => issue.Code == "shift_time");
        Assert.Contains(result.Diagnostics, issue => issue.Code == "staffing");
        Assert.Null(result.Solver);
        Assert.Equal(ScheduleStatus.InvalidInput, GreedyScheduler.Solve(invalid).Status);
    }

    [Theory]
    [InlineData("""{"start":"2027-02-06T08:00:00","end":"2027-02-06T09:00:00Z"}""")]
    [InlineData("""{"start":"2027-02-06T08:00:00Z"}""")]
    [InlineData("""{"start":"2027-02-06T08:00:00Z","start":"2027-02-06T08:30:00Z","end":"2027-02-06T09:00:00Z"}""")]
    public void JsonRejectsMissingOffsetsMissingFieldsAndDuplicateProperties(string json) =>
        Assert.Throws<JsonException>(() => JsonSerializer.Deserialize<TimeWindow>(json, ScheduleJson.Options));

    private static T Example<T>(string name) =>
        JsonSerializer.Deserialize<T>(
            File.ReadAllText(Path.Combine(AppContext.BaseDirectory, "examples", name + ".json")),
            ScheduleJson.Options)!;

    private static long ExhaustiveObjective(SchedulingProblem problem)
    {
        var positions = problem.Shifts.SelectMany(shift => shift.Requirements.SelectMany(requirement =>
            Enumerable.Repeat((Shift: shift, requirement.Role), requirement.Count))).ToArray();
        var members = new Member[positions.Length];
        var best = long.MaxValue;

        void Enumerate(int index)
        {
            if (index < positions.Length)
            {
                foreach (var member in problem.Members)
                {
                    members[index] = member;
                    Enumerate(index + 1);
                }
                return;
            }

            var loads = problem.Members.ToDictionary(member => member.Id, _ => 0L);
            long points = 0;
            for (var i = 0; i < positions.Length; i++)
            {
                var (shift, role) = positions[i];
                var member = members[i];
                if (!member.Roles.Contains(role) ||
                    !member.Availability.Any(window => window.Start <= shift.Start && window.End >= shift.End))
                {
                    return;
                }
                for (var j = 0; j < i; j++)
                {
                    var other = positions[j].Shift;
                    if (members[j].Id == member.Id && other.End > shift.Start && other.Start < shift.End)
                    {
                        return;
                    }
                }
                loads[member.Id] += (long)(shift.End - shift.Start).TotalMinutes;
                points += member.Preferences?.GetValueOrDefault(shift.Id) ?? 0;
            }

            var objective = (loads.Values.Max() - loads.Values.Min()) * (3L * positions.Length + 1) - points;
            best = Math.Min(best, objective);
        }

        Enumerate(0);
        return best;
    }
}
