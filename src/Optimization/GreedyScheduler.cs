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

        var lockIssues = ScheduleValidator.ValidateLocks(problem);
        if (lockIssues.Count > 0)
        {
            return new(ScheduleStatus.Incomplete, [], lockIssues);
        }

        var demands = StaffingDemand.FromProblem(problem, cancellationToken).OrderBy(demand => demand.Candidates.Count)
            .ThenBy(demand => demand.Shift.Start)
            .ThenBy(demand => demand.Shift.Id, StringComparer.Ordinal)
            .ThenBy(demand => demand.Requirement.Role, StringComparer.Ordinal);
        var assignments = new List<Assignment>(problem.LockedAssignments ?? []);
        var assignedShifts = problem.Members.ToDictionary(member => member.Id, _ => new List<Shift>(), StringComparer.Ordinal);
        var load = problem.Members.ToDictionary(member => member.Id, _ => 0L, StringComparer.Ordinal);

        var lockedCounts = assignments.ToLookup(assignment => (assignment.ShiftId, assignment.Role));
        if (assignments.Count > 0)
        {
            var shifts = problem.Shifts.ToDictionary(shift => shift.Id, StringComparer.Ordinal);
            foreach (var assignment in assignments)
            {
                var shift = shifts[assignment.ShiftId];
                assignedShifts[assignment.MemberId].Add(shift);
                load[assignment.MemberId] += shift.DurationMinutes;
            }
        }

        foreach (var demand in demands)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var shift = demand.Shift;
            var selected = demand.Candidates
                .Where(member => !assignedShifts[member.Id].Any(other => shift.Start < other.End && other.Start < shift.End))
                .Where(member => member.MaximumMinutes is not int maximum || load[member.Id] + shift.DurationMinutes <= maximum)
                .OrderBy(member => load[member.Id])
                .ThenByDescending(member => member.PreferenceFor(shift.Id))
                .ThenBy(member => member.Id, StringComparer.Ordinal)
                .Take(demand.Requirement.Count - lockedCounts[(shift.Id, demand.Requirement.Role)].Count())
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
