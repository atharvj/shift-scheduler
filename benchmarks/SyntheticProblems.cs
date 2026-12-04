using ShiftScheduler.Scheduling;

namespace ShiftScheduler.Benchmarks;

internal static class SyntheticProblems
{
    private static readonly string[] Roles = ["check-in", "equipment", "safety"];
    private static readonly int[] Durations = [45, 60, 75, 90];

    internal static SchedulingProblem Generate(ProblemSize size, int seed)
    {
        var random = new Random(seed);
        var roster = Enumerable.Range(0, size.Members).Select(index =>
            new Member($"member-{index:D3}",
                Roles.Where((_, role) => role == index % Roles.Length || random.NextDouble() < 0.25).ToArray(), []))
            .ToArray();
        var availability = roster.Select(_ => new List<TimeWindow>()).ToArray();
        var preferences = roster.Select(_ => new Dictionary<string, int>(StringComparer.Ordinal)).ToArray();
        var shifts = new List<Shift>();
        var shiftsPerBlock = Math.Clamp(size.Members / 3, 1, 4);
        var anchors = Enumerable.Range(0, size.Members).ToArray();
        var periodStart = new DateTimeOffset(2027, 2, 1, 12, 0, 0, TimeSpan.Zero);

        for (var index = 0; index < size.Shifts; index++)
        {
            var offsetInBlock = index % shiftsPerBlock;
            if (offsetInBlock == 0)
            {
                random.Shuffle(anchors);
            }

            // Each shift has two distinct qualified volunteers in the planted solution.
            // Volunteers used in one block are distinct, even for overlapping shifts.
            var first = anchors[2 * offsetInBlock];
            var second = anchors[2 * offsetInBlock + 1];
            var selectedRoles = new[] { PickRole(roster[first], random), PickRole(roster[second], random) };
            var start = periodStart.AddMinutes(index / shiftsPerBlock * 180 + offsetInBlock * 15);
            var end = start.AddMinutes(Durations[random.Next(Durations.Length)]);
            var shiftId = $"shift-{index:D3}";
            shifts.Add(new(shiftId, start, end,
                selectedRoles.GroupBy(role => role).Select(group => new RoleRequirement(group.Key, group.Count())).ToArray()));

            for (var member = 0; member < roster.Length; member++)
            {
                if (member == first || member == second || random.NextDouble() < 0.40)
                {
                    availability[member].Add(new(start, end));
                    preferences[member][shiftId] = random.Next(0, Member.MaxPreferencePoints + 1);
                }
            }
        }

        return new(roster.Select((member, index) => member with
        {
            Availability = availability[index],
            Preferences = preferences[index]
        }).ToArray(), shifts);
    }

    private static string PickRole(Member member, Random random) =>
        member.Roles[random.Next(member.Roles.Count)];
}
