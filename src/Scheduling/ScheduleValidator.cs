namespace ShiftScheduler.Scheduling;

public static class ScheduleValidator
{
    public static ScheduleValidation Validate(SchedulingProblem? problem, IReadOnlyList<Assignment>? assignments) =>
        ValidateCore(problem, assignments, requireCoverage: true);

    public static ScheduleValidation ValidateCapacity(SchedulingProblem problem, IReadOnlyList<Assignment> assignments) =>
        ValidateCore(problem, assignments, requireCoverage: false);

    public static IReadOnlyList<SchedulingIssue> ValidateLocks(SchedulingProblem problem) =>
        problem.LockedAssignments is { Count: > 0 } locks
            ? ValidateCore(problem, locks, requireCoverage: false).Issues
            : [];

    private static ScheduleValidation ValidateCore(SchedulingProblem? problem, IReadOnlyList<Assignment>? assignments, bool requireCoverage)
    {
        var inputIssues = ProblemValidator.Validate(problem);
        if (inputIssues.Count > 0)
        {
            return new(inputIssues, null);
        }

        if (assignments is null)
        {
            return new([new("assignment_list", "Provide an array of assignments.")], null);
        }

        var members = problem!.Members.ToDictionary(member => member.Id, StringComparer.Ordinal);
        var shifts = problem.Shifts.ToDictionary(shift => shift.Id, StringComparer.Ordinal);
        var staffing = problem.Shifts.SelectMany(shift => shift.Requirements.Select(
                requirement => (Key: (shift.Id, requirement.Role), requirement.Count)))
            .ToDictionary(entry => entry.Key, entry => entry.Count);

        var issues = new List<SchedulingIssue>();
        var seen = new HashSet<Assignment>();
        var covered = new Dictionary<(string, string), int>();
        var shiftsByMember = members.Keys.ToDictionary(id => id, _ => new List<Shift>(), StringComparer.Ordinal);
        var load = members.Keys.ToDictionary(id => id, _ => 0L, StringComparer.Ordinal);
        long preferencePoints = 0;

        foreach (var assignment in assignments)
        {
            if (assignment is null || !ProblemValidator.IsIdentifier(assignment.MemberId) ||
                !ProblemValidator.IsIdentifier(assignment.ShiftId) || !ProblemValidator.IsIdentifier(assignment.Role))
            {
                issues.Add(new("assignment_fields", "Every assignment needs a member ID, shift ID and role."));
                continue;
            }

            if (!seen.Add(assignment))
            {
                issues.Add(new("duplicate_assignment", $"Duplicate assignment for member '{assignment.MemberId}' on shift '{assignment.ShiftId}' as '{assignment.Role}'."));
                continue;
            }

            if (!members.TryGetValue(assignment.MemberId, out var member) ||
                !shifts.TryGetValue(assignment.ShiftId, out var shift))
            {
                issues.Add(new("assignment_reference", $"Assignment refers to unknown member '{assignment.MemberId}' or shift '{assignment.ShiftId}'."));
                continue;
            }

            shiftsByMember[member.Id].Add(shift);
            var key = (shift.Id, assignment.Role);
            var eligible = staffing.ContainsKey(key) && member.Roles.Contains(assignment.Role, StringComparer.Ordinal);
            var available = CoversInterval(shift, member.Availability);
            if (!eligible)
            {
                issues.Add(new("role_eligibility", $"Member '{member.Id}' cannot fill role '{assignment.Role}' on shift '{shift.Id}'."));
            }
            if (!available)
            {
                issues.Add(new("member_unavailable", $"Member '{member.Id}' is unavailable for part or all of shift '{shift.Id}'."));
            }

            if (eligible && available)
            {
                covered[key] = covered.GetValueOrDefault(key) + 1;
                load[member.Id] += shift.DurationMinutes;
                preferencePoints += member.PreferenceFor(shift.Id);
            }
        }

        if (problem.LockedAssignments is { } locks)
        {
            foreach (var assignment in locks)
            {
                if (!seen.Contains(assignment))
                {
                    issues.Add(new("missing_lock", $"Keep member '{assignment.MemberId}' on shift '{assignment.ShiftId}' for '{assignment.Role}', or unlock it before moving the assignment."));
                }
            }
        }

        foreach (var (memberId, assignedShifts) in shiftsByMember)
        {
            if (members[memberId].MaximumMinutes is int maximum && load[memberId] > maximum)
            {
                issues.Add(new("member_capacity", $"Member '{memberId}' exceeds the {maximum}-minute workload limit."));
            }

            Shift? latestEnd = null;
            foreach (var shift in assignedShifts.OrderBy(shift => shift.Start))
            {
                if (latestEnd is not null && shift.Start < latestEnd.End)
                {
                    issues.Add(new("overlap", $"Member '{memberId}' has simultaneous assignments on '{latestEnd.Id}' and '{shift.Id}'."));
                }

                if (latestEnd is null || shift.End > latestEnd.End)
                {
                    latestEnd = shift;
                }
            }
        }

        long filledPositions = 0;
        long requiredPositions = 0;
        foreach (var (key, required) in staffing)
        {
            var assigned = covered.GetValueOrDefault(key);
            if (assigned > required || (requireCoverage && assigned < required))
            {
                issues.Add(new("staffing_coverage", $"Shift '{key.Id}' needs {required} for '{key.Role}', with {assigned} assigned and eligible."));
            }

            filledPositions += Math.Min(assigned, required);
            requiredPositions += required;
        }

        return new(issues, new(filledPositions, requiredPositions, load.Values.Max() - load.Values.Min(), preferencePoints));
    }

    private static bool CoversInterval(Shift shift, IReadOnlyList<TimeWindow> availability)
    {
        // Follow the span covered from the shift's first minute until a gap or its end.
        var coveredUntil = shift.Start;
        foreach (var window in availability.OrderBy(window => window.Start))
        {
            if (window.Start > coveredUntil)
            {
                break;
            }
            if (window.End > coveredUntil)
            {
                coveredUntil = window.End;
            }
            if (coveredUntil >= shift.End)
            {
                return true;
            }
        }

        return false;
    }
}
