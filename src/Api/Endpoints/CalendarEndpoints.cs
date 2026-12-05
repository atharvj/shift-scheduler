using System.Globalization;
using System.Security.Claims;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ShiftScheduler.Api.Data;
using ShiftScheduler.Api.Jobs;

namespace ShiftScheduler.Api.Endpoints;

internal static class CalendarEndpoints
{
    internal static void MapCalendarEndpoints(this RouteGroupBuilder api)
    {
        api.MapGet("/organizations/{organizationId:guid}/calendar.ics", ReadOrganization).WithTags("Calendars");
        api.MapGet("/member/organizations/{organizationId:guid}/calendar.ics", ReadPersonal).WithTags("Calendars");
    }

    private static async Task<IResult> ReadOrganization(Guid organizationId, ClaimsPrincipal user, SchedulingDbContext db,
        CancellationToken token)
    {
        if (!await db.OwnsOrganization(user, organizationId, token)) return Results.NotFound();
        return await ExportAsync(db, organizationId, null, token);
    }

    private static async Task<IResult> ReadPersonal(Guid organizationId, ClaimsPrincipal user, SchedulingDbContext db,
        CancellationToken token)
    {
        var access = await MemberEndpoints.FindAccessAsync(db, user, organizationId, token);
        return access is null ? Results.NotFound() : await ExportAsync(db, organizationId, access.MemberId, token);
    }

    private static async Task<IResult> ExportAsync(SchedulingDbContext db, Guid organizationId, Guid? memberId, CancellationToken token)
    {
        var publications = db.Publications.Where(row => row.OrganizationId == organizationId);
        var latest = publications.Where(row => row.Id == publications.Where(other => other.PeriodId == row.PeriodId)
            .OrderByDescending(other => other.PublishedAt).ThenByDescending(other => other.Id)
            .Select(other => other.Id).First());
        var rows = await (
            from publication in latest
            join assignment in db.Assignments on new { publication.OrganizationId, publication.PeriodId, publication.JobId }
                equals new { assignment.OrganizationId, assignment.PeriodId, assignment.JobId }
            where memberId == null || assignment.MemberId == memberId
            join shift in db.Shifts on new { assignment.OrganizationId, assignment.PeriodId, assignment.ShiftId }
                equals new { shift.OrganizationId, shift.PeriodId, ShiftId = shift.Id }
            join member in db.Members on new { assignment.OrganizationId, assignment.MemberId }
                equals new { member.OrganizationId, MemberId = member.Id }
            select new { shift.Id, Name = shift.OriginalName ?? shift.Name, publication.JobId, publication.PublishedAt, Member = member.Name, assignment.Role }
        ).ToArrayAsync(token);

        var jobIds = rows.Select(row => row.JobId).Distinct().ToArray();
        var stored = await db.Jobs.Where(row => row.OrganizationId == organizationId && jobIds.Contains(row.Id))
            .Select(row => new { row.Id, row.InputJson }).ToArrayAsync(token);
        var snapshots = stored.ToDictionary(row => row.Id, row => ProblemSnapshot.Deserialize(row.InputJson).Shifts
            .ToDictionary(shift => Guid.Parse(shift.Id)));
        var events = rows.Select(row =>
        {
            var shift = snapshots[row.JobId][row.Id];
            return new { row.Id, Name = shift.Name ?? row.Name, shift.Start, shift.End, row.PublishedAt, row.Member, row.Role };
        }).GroupBy(row => new { row.Id, row.Name, row.Start, row.End, row.PublishedAt })
            .OrderBy(group => group.Key.Start).ThenBy(group => group.Key.Id);
        var result = new StringBuilder("BEGIN:VCALENDAR\r\nVERSION:2.0\r\nPRODID:-//Shift Scheduler//Published Schedule//EN\r\nCALSCALE:GREGORIAN\r\n");
        foreach (var group in events)
        {
            var shift = group.Key;
            var uid = memberId is Guid member ? $"{shift.Id:N}-{member:N}" : $"{shift.Id:N}-organization";
            var roles = memberId.HasValue
                ? string.Join(", ", group.Select(row => row.Role).Order(StringComparer.Ordinal))
                : string.Join("\n", group.OrderBy(row => row.Role, StringComparer.Ordinal).ThenBy(row => row.Member, StringComparer.Ordinal)
                    .Select(row => $"{row.Role}: {row.Member}"));

            result.Append("BEGIN:VEVENT\r\n");
            AddLine(result, $"UID:{uid}@shift-scheduler");
            AddLine(result, $"DTSTAMP:{Utc(DateTimeOffset.FromUnixTimeMilliseconds(shift.PublishedAt))}");
            AddLine(result, $"DTSTART:{Utc(shift.Start)}");
            AddLine(result, $"DTEND:{Utc(shift.End)}");
            AddLine(result, $"SUMMARY:{Escape(shift.Name)}");
            AddLine(result, $"DESCRIPTION:{Escape(roles)}");
            result.Append("END:VEVENT\r\n");
        }

        result.Append("END:VCALENDAR\r\n");
        var fileName = memberId.HasValue ? "my-shifts.ics" : "organization-schedule.ics";
        return Results.File(Encoding.UTF8.GetBytes(result.ToString()), "text/calendar; charset=utf-8", fileName);
    }

    private static string Utc(DateTimeOffset value) =>
        value.UtcDateTime.ToString("yyyyMMdd'T'HHmmss'Z'", CultureInfo.InvariantCulture);

    private static string Escape(string text) => text.Replace("\\", "\\\\", StringComparison.Ordinal)
        .Replace("\r\n", "\\n", StringComparison.Ordinal)
        .Replace("\r", "\\n", StringComparison.Ordinal)
        .Replace("\n", "\\n", StringComparison.Ordinal)
        .Replace(",", "\\,", StringComparison.Ordinal)
        .Replace(";", "\\;", StringComparison.Ordinal);

    private static void AddLine(StringBuilder result, string value)
    {
        var bytes = 0;
        foreach (var rune in value.EnumerateRunes())
        {
            if (bytes + rune.Utf8SequenceLength > 75)
            {
                result.Append("\r\n ");
                bytes = 1;
            }

            result.Append(rune.ToString());
            bytes += rune.Utf8SequenceLength;
        }

        result.Append("\r\n");
    }
}
