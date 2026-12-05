using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ShiftScheduler.Api.Data;
using ShiftScheduler.Api.Endpoints;
using ShiftScheduler.Scheduling;

namespace ShiftScheduler.Api.Jobs;

internal static class ProblemSnapshot
{
    internal static async Task<SchedulingProblem> ReadAsync(SchedulingDbContext db, SchedulingPeriod period, CancellationToken token)
    {
        var organizationId = period.OrganizationId;
        var periodId = period.Id;
        var enrolled = db.PeriodMembers.Where(row => row.OrganizationId == organizationId && row.PeriodId == periodId);
        var memberIds = await enrolled.Select(row => row.MemberId).ToArrayAsync(token);
        var roles = (await db.MemberRoles.Where(row => row.OrganizationId == organizationId &&
                enrolled.Any(member => member.MemberId == row.MemberId)).ToArrayAsync(token))
            .ToLookup(row => row.MemberId, row => row.Role);
        var availability = (await db.Availability.Where(row => row.OrganizationId == organizationId && row.PeriodId == periodId)
                .ToArrayAsync(token)).ToLookup(row => row.MemberId,
            row => new TimeWindow(ApiInput.FromMinute(row.StartMinute), ApiInput.FromMinute(row.EndMinute)));
        var preferences = (await db.Preferences.Where(row => row.OrganizationId == organizationId && row.PeriodId == periodId)
            .ToArrayAsync(token)).ToLookup(row => row.MemberId);
        var shifts = await db.Shifts.Where(row => row.OrganizationId == organizationId && row.PeriodId == periodId).ToArrayAsync(token);
        var staffing = (await db.Requirements.Where(row => row.OrganizationId == organizationId && row.PeriodId == periodId && !row.IsRetired)
            .ToArrayAsync(token)).ToLookup(row => row.ShiftId);

        var locks = await db.AssignmentLocks.AsNoTracking().Where(row => row.OrganizationId == organizationId && row.PeriodId == periodId)
            .OrderBy(row => row.ShiftId).ThenBy(row => row.MemberId).ToArrayAsync(token);

        return new(
            memberIds.Order().Select(id => new Member(id.ToString("D"), roles[id].Order(StringComparer.Ordinal).ToArray(),
                availability[id].OrderBy(window => window.Start).ThenBy(window => window.End).ToArray(),
                preferences[id].OrderBy(row => row.ShiftId).ToDictionary(row => row.ShiftId.ToString("D"), row => row.Points))).ToArray(),
            shifts.OrderBy(row => row.StartMinute).ThenBy(row => row.Id).Select(shift => new Shift(shift.Id.ToString("D"),
                ApiInput.FromMinute(shift.StartMinute), ApiInput.FromMinute(shift.EndMinute),
                staffing[shift.Id].OrderBy(row => row.Role, StringComparer.Ordinal)
                    .Select(row => new RoleRequirement(row.Role, row.Count)).ToArray(), shift.Name)).ToArray(),
            locks.Length == 0 ? null : locks.Select(row => new Assignment(row.MemberId.ToString("D"), row.ShiftId.ToString("D"), row.Role)).ToArray());
    }

    internal static SchedulingProblem Deserialize(string json) =>
        JsonSerializer.Deserialize<SchedulingProblem>(json, ScheduleJson.Options)
        ?? throw new InvalidOperationException("A scheduling job has no input snapshot.");

    internal static async Task<SchedulingProblem> ReadStoredAsync(SchedulingDbContext db, ScheduleDraft draft, CancellationToken token) =>
        Deserialize(await db.Jobs.Where(row => row.OrganizationId == draft.OrganizationId &&
                row.PeriodId == draft.PeriodId && row.Id == draft.JobId)
            .Select(row => row.InputJson).SingleAsync(token));

    internal static async Task<ShiftResponse[]> DescribeShiftsAsync(SchedulingDbContext db, ScheduleDraft draft,
        SchedulingProblem snapshot, CancellationToken token)
    {
        if (snapshot.Shifts.All(shift => shift.Name is not null)) return DescribeShifts(snapshot);
        // Jobs from before shift editing captured times and staffing, but used the original display name.
        var originalNames = await db.Shifts.Where(row => row.OrganizationId == draft.OrganizationId && row.PeriodId == draft.PeriodId)
            .ToDictionaryAsync(row => row.Id, row => row.OriginalName ?? row.Name, token);
        return DescribeShifts(snapshot, originalNames);
    }

    internal static ShiftResponse[] DescribeShifts(SchedulingProblem snapshot, IReadOnlyDictionary<Guid, string>? legacyNames = null) =>
        snapshot.Shifts.Select(shift =>
        {
            var id = Guid.Parse(shift.Id);
            return new ShiftResponse(id, shift.Name ?? legacyNames?.GetValueOrDefault(id) ?? "Shift",
                shift.Start, shift.End, shift.Requirements);
        }).ToArray();
}
