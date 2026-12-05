using ShiftScheduler.Scheduling;

namespace ShiftScheduler.Optimization;

public static class GreedyScheduler
{
    public static SolveResult Solve(SchedulingProblem problem) => SolveCancellable(problem, CancellationToken.None);

    internal static SolveResult SolveCancellable(SchedulingProblem problem, CancellationToken cancellationToken)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var issues = ProblemValidator.Validate(problem);
        if (issues.Count > 0)
        {
            return new(ScheduleStatus.InvalidInput, [], issues);
        }

        var demands = StaffingDemand.FromProblem(problem, cancellationToken).OrderBy(demand => demand.Candidates.Count)
            .ThenBy(demand => demand.Shift.Start)
            .ThenBy(demand => demand.Shift.Id, StringComparer.Ordinal)
            .ThenBy(demand => demand.Requirement.Role, StringComparer.Ordinal);
        var assignments = new List<Assignment>();
        var assignedShifts = problem.Members.ToDictionary(member => member.Id, _ => new List<Shift>(), StringComparer.Ordinal);
        var load = problem.Members.ToDictionary(member => member.Id, _ => 0L, StringComparer.Ordinal);

        foreach (var demand in demands)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var shift = demand.Shift;
            var selected = demand.Candidates
                .Where(member => !assignedShifts[member.Id].Any(other => shift.Start < other.End && other.Start < shift.End))
                .OrderBy(member => load[member.Id])
                .ThenByDescending(member => member.PreferenceFor(shift.Id))
                .ThenBy(member => member.Id, StringComparer.Ordinal)
                .Take(demand.Requirement.Count)
                .ToArray();

            foreach (var member in selected)
            {
                assignments.Add(new(member.Id, shift.Id, demand.Requirement.Role));
                assignedShifts[member.Id].Add(shift);
                load[member.Id] += shift.DurationMinutes;
            }
        }

        var validation = ScheduleValidator.Validate(problem, assignments);
        return validation.IsValid
            ? new(ScheduleStatus.Feasible, assignments, [], validation)
            : new(ScheduleStatus.Incomplete, assignments,
                [new("greedy_open_positions", "Greedy left positions open. Run CP-SAT to search for a complete schedule.")], validation);
    }
}
