namespace ShiftScheduler.Scheduling;

public static class ProblemValidator
{
    public static IReadOnlyList<SchedulingIssue> Validate(SchedulingProblem? problem)
    {
        if (problem?.Members is not { Count: > 0 } || problem.Shifts is not { Count: > 0 })
        {
            return [new("empty_problem", "Provide at least one member and one shift.")];
        }

        var issues = new List<SchedulingIssue>();
        var shiftIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var shift in problem.Shifts)
        {
            if (shift is null || !IsIdentifier(shift.Id) || !shiftIds.Add(shift.Id))
            {
                issues.Add(new("shift_id", "Each shift must have a unique, nonblank ID."));
                continue;
            }

            if (!IsValidInterval(shift.Start, shift.End))
            {
                issues.Add(new("shift_time", $"Shift '{shift.Id}' needs an increasing whole-minute interval."));
            }

            if (shift.Requirements is not { Count: > 0 })
            {
                issues.Add(new("staffing", $"Shift '{shift.Id}' needs at least one staffing requirement."));
                continue;
            }

            var roles = new HashSet<string>(StringComparer.Ordinal);
            foreach (var requirement in shift.Requirements)
            {
                if (requirement is null || !IsIdentifier(requirement.Role) ||
                    !roles.Add(requirement.Role) || requirement.Count <= 0)
                {
                    issues.Add(new("staffing", $"Shift '{shift.Id}' needs a unique role and positive count per requirement."));
                }
            }
        }

        var memberIds = new HashSet<string>(StringComparer.Ordinal);
        foreach (var member in problem.Members)
        {
            if (member is null || !IsIdentifier(member.Id) || !memberIds.Add(member.Id))
            {
                issues.Add(new("member_id", "Each member must have a unique, nonblank ID."));
                continue;
            }

            if (member.MaximumMinutes < 0)
            {
                issues.Add(new("member_capacity", $"Member '{member.Id}' needs a nonnegative maximum workload."));
            }

            if (member.Roles is null || member.Roles.Any(role => !IsIdentifier(role)) ||
                member.Roles.Distinct(StringComparer.Ordinal).Count() != member.Roles.Count)
            {
                issues.Add(new("member_roles", $"Member '{member.Id}' needs a list of distinct, nonblank roles."));
            }

            if (member.Availability is null ||
                member.Availability.Any(window => window is null || !IsValidInterval(window.Start, window.End)))
            {
                issues.Add(new("availability", $"Member '{member.Id}' needs a list of increasing whole-minute intervals."));
            }

            if (member.Preferences is not null)
            {
                foreach (var (shiftId, points) in member.Preferences)
                {
                    if (!shiftIds.Contains(shiftId) || points is < 0 or > Member.MaxPreferencePoints)
                    {
                        issues.Add(new("preference", $"Member '{member.Id}' needs a known shift and a preference from 0 to {Member.MaxPreferencePoints} for each entry."));
                    }
                }
            }
        }

        if (problem.LockedAssignments is { } locks)
        {
            var distinct = new HashSet<Assignment>();
            foreach (var assignment in locks)
            {
                if (assignment is null || !memberIds.Contains(assignment.MemberId) || !shiftIds.Contains(assignment.ShiftId) ||
                    !IsIdentifier(assignment.Role) || !distinct.Add(assignment))
                {
                    issues.Add(new("invalid_lock", "Each locked assignment needs a known member and shift, a role, and must appear once."));
                }
            }
        }

        return issues;
    }

    internal static bool IsIdentifier(string? value) =>
        !string.IsNullOrWhiteSpace(value) && value == value.Trim() && !value.Any(char.IsControl);

    private static bool IsValidInterval(DateTimeOffset start, DateTimeOffset end) =>
        start < end &&
        start.UtcTicks % TimeSpan.TicksPerMinute == 0 &&
        end.UtcTicks % TimeSpan.TicksPerMinute == 0;
}
