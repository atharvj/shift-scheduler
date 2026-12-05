using ShiftScheduler.Scheduling;

namespace ShiftScheduler.Optimization;

internal sealed record StaffingDemand(Shift Shift, RoleRequirement Requirement, IReadOnlyList<Member> Candidates)
{
    internal static StaffingDemand[] FromProblem(SchedulingProblem problem, CancellationToken cancellationToken)
    {
        var availability = problem.Members.ToDictionary(member => member.Id, MergeAvailability, StringComparer.Ordinal);
        var demands = new List<StaffingDemand>();
        foreach (var shift in problem.Shifts)
        {
            cancellationToken.ThrowIfCancellationRequested();
            var available = problem.Members.Where(member =>
                availability[member.Id].Any(window => window.Start <= shift.Start && window.End >= shift.End)).ToArray();
            foreach (var requirement in shift.Requirements)
            {
                var candidates = available.Where(member => member.Roles.Contains(requirement.Role, StringComparer.Ordinal)).ToArray();
                demands.Add(new(shift, requirement, candidates));
            }
        }

        return [.. demands];
    }

    private static List<TimeWindow> MergeAvailability(Member member)
    {
        var merged = new List<TimeWindow>();
        foreach (var window in member.Availability.OrderBy(window => window.Start))
        {
            if (merged.Count == 0 || window.Start > merged[^1].End)
            {
                merged.Add(window);
            }
            else if (window.End > merged[^1].End)
            {
                merged[^1] = merged[^1] with { End = window.End };
            }
        }

        return merged;
    }
}
