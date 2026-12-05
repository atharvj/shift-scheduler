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
        var staffing = (await db.Requirements.Where(row => row.OrganizationId == organizationId && row.PeriodId == periodId)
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
                    .Select(row => new RoleRequirement(row.Role, row.Count)).ToArray())).ToArray(),
            locks.Length == 0 ? null : locks.Select(row => new Assignment(row.MemberId.ToString("D"), row.ShiftId.ToString("D"), row.Role)).ToArray());
    }
}
