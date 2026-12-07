namespace ShiftScheduler.Scheduling;

public sealed record SchedulingProblem(IReadOnlyList<Member> Members, IReadOnlyList<Shift> Shifts,
    IReadOnlyList<Assignment>? LockedAssignments = null);

public sealed record Member(
    string Id,
    IReadOnlyList<string> Roles,
    IReadOnlyList<TimeWindow> Availability,
    IReadOnlyDictionary<string, int>? Preferences = null,
    int? MaximumMinutes = null)
{
    public const int MaxPreferencePoints = 3;

    public int PreferenceFor(string shiftId) => Preferences?.GetValueOrDefault(shiftId) ?? 0;
}

public sealed record TimeWindow(DateTimeOffset Start, DateTimeOffset End);

public sealed record Shift(
    string Id,
    DateTimeOffset Start,
    DateTimeOffset End,
    IReadOnlyList<RoleRequirement> Requirements,
    string? Name = null)
{
    public long DurationMinutes => (End - Start).Ticks / TimeSpan.TicksPerMinute;
}

public sealed record RoleRequirement(string Role, int Count);

public sealed record Assignment(string MemberId, string ShiftId, string Role);

public sealed record SchedulingIssue(string Code, string Message);

public enum ScheduleStatus
{
    Optimal,
    Feasible,
    Infeasible,
    Unknown,
    InvalidInput,
    Incomplete,
    SolverError
}

public sealed record SolveResult(
    ScheduleStatus Status,
    IReadOnlyList<Assignment> Assignments,
    IReadOnlyList<SchedulingIssue> Diagnostics,
    ScheduleValidation? Validation = null,
    SolverStatistics? Solver = null);

public sealed record SolverStatistics(
    double WallTimeMilliseconds,
    long Branches,
    double? ObjectiveValue = null,
    double? BestObjectiveBound = null);

public sealed record ScheduleQuality(
    long FilledPositions,
    long RequiredPositions,
    long WorkloadRangeMinutes,
    long PreferencePoints)
{
    public static long FairnessWeight(long requiredPositions) => Member.MaxPreferencePoints * requiredPositions + 1;
}

public sealed record ScheduleValidation(
    IReadOnlyList<SchedulingIssue> Issues,
    ScheduleQuality? Quality)
{
    public bool IsValid => Issues.Count == 0;
}
