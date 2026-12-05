using ShiftScheduler.Optimization;
using ShiftScheduler.Scheduling;

namespace ShiftScheduler.Api.Data;

public sealed class Organization
{
    public Guid Id { get; init; }
    public required string OwnerKey { get; init; }
    public bool IsDemo { get; init; }
    public required string Name { get; init; }
}

public sealed class RosterMember
{
    public Guid Id { get; init; }
    public Guid OrganizationId { get; init; }
    public required string Name { get; init; }
}

public sealed class MemberRole
{
    public Guid OrganizationId { get; init; }
    public Guid MemberId { get; init; }
    public required string Role { get; init; }
}

public sealed class SchedulingPeriod
{
    public Guid Id { get; init; }
    public Guid OrganizationId { get; init; }
    public required string Name { get; init; }
    public Guid Revision { get; set; }
}

public sealed class PeriodMember
{
    public Guid OrganizationId { get; init; }
    public Guid PeriodId { get; init; }
    public Guid MemberId { get; init; }
}

public sealed class AvailabilityWindow
{
    public Guid Id { get; init; }
    public Guid OrganizationId { get; init; }
    public Guid PeriodId { get; init; }
    public Guid MemberId { get; init; }
    public long StartMinute { get; init; }
    public long EndMinute { get; init; }
}

public sealed class ShiftDefinition
{
    public Guid Id { get; init; }
    public Guid OrganizationId { get; init; }
    public Guid PeriodId { get; init; }
    public required string Name { get; set; }
    public string? OriginalName { get; set; }
    public long StartMinute { get; set; }
    public long EndMinute { get; set; }
}

public sealed class StaffingRequirement
{
    public Guid OrganizationId { get; init; }
    public Guid PeriodId { get; init; }
    public Guid ShiftId { get; init; }
    public required string Role { get; init; }
    public int Count { get; set; }
    public bool IsRetired { get; set; }
}

public sealed class ShiftPreference
{
    public Guid OrganizationId { get; init; }
    public Guid PeriodId { get; init; }
    public Guid MemberId { get; init; }
    public Guid ShiftId { get; init; }
    public int Points { get; set; }
}

public enum JobState
{
    Queued,
    Running,
    Completed,
    Failed,
    Cancelled
}

public sealed class SchedulingJob
{
    public Guid Id { get; init; }
    public Guid OrganizationId { get; init; }
    public Guid PeriodId { get; init; }
    public Guid InputRevision { get; init; }
    public Guid Version { get; set; }
    public required string InputJson { get; init; }
    public required string Engine { get; init; }
    public int BudgetMilliseconds { get; init; }
    public int SolverSeed { get; init; }
    public int SolverWorkers { get; init; }
    public long QueuedAt { get; init; }
    public long? StartedAt { get; set; }
    public long? FinishedAt { get; set; }
    public JobState State { get; set; }
    public int? ActiveSlot { get; set; }
    public ScheduleStatus? ResultStatus { get; set; }
    public ScheduleStatus? SolverStatus { get; set; }
    public SolutionSource Source { get; set; }
    public bool ProvenOptimal { get; set; }
    public string DiagnosticsJson { get; set; } = "[]";
    public string? SolverStatisticsJson { get; set; }
}

public sealed class ScheduleDraft
{
    public Guid JobId { get; init; }
    public Guid OrganizationId { get; init; }
    public Guid PeriodId { get; init; }
    public Guid InputRevision { get; init; }
    public long CreatedAt { get; init; }
}

public sealed class DraftAssignment
{
    public Guid JobId { get; init; }
    public Guid OrganizationId { get; init; }
    public Guid PeriodId { get; init; }
    public Guid MemberId { get; init; }
    public Guid ShiftId { get; init; }
    public required string Role { get; init; }
}

public sealed class MemberAccessGrant
{
    public Guid OrganizationId { get; init; }
    public Guid MemberId { get; init; }
    public Guid AccountId { get; init; }
    public long GrantedAt { get; init; }
}

public sealed class MemberInvitation
{
    public Guid Id { get; init; }
    public Guid OrganizationId { get; init; }
    public Guid MemberId { get; init; }
    public required string TokenHash { get; init; }
    public long ExpiresAt { get; init; }
    public long? RedeemedAt { get; set; }
    public long? RevokedAt { get; set; }
}

public sealed class PublishedSchedule
{
    public Guid Id { get; init; }
    public Guid OrganizationId { get; init; }
    public Guid PeriodId { get; init; }
    public Guid JobId { get; init; }
    public long PublishedAt { get; init; }
}

public sealed class AssignmentLock
{
    public Guid OrganizationId { get; init; }
    public Guid PeriodId { get; init; }
    public Guid ShiftId { get; init; }
    public Guid MemberId { get; init; }
    public required string Role { get; init; }
}
