using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using ShiftScheduler.Api.Data;

namespace ShiftScheduler.Api.Endpoints;

internal static class DemoWorkspace
{
    internal static async Task<IResult> CreateAsync(ClaimsPrincipal user, SchedulingDbContext db, TimeProvider clock, CancellationToken token)
    {
        var owner = OrganizerIdentity.OwnerKey(user);
        var existing = db.Organizations.AsNoTracking().Where(row => row.OwnerKey == owner && row.IsDemo);
        var demo = await existing.FirstOrDefaultAsync(token);
        if (demo is not null) return Result(demo);

        demo = new Organization
        {
            Id = Guid.NewGuid(),
            OwnerKey = owner,
            Name = "Maple Street Pantry",
            IsDemo = true
        };
        var period = new SchedulingPeriod { Id = Guid.NewGuid(), OrganizationId = demo.Id, Name = "Pantry volunteer week", Revision = Guid.NewGuid() };
        db.Organizations.Add(demo);
        db.Periods.Add(period);

        var today = clock.GetUtcNow().UtcDateTime.Date;
        var monday = new DateTimeOffset(today.AddDays(-((int)today.DayOfWeek + 6) % 7), TimeSpan.Zero);
        var people = new[]
        {
            ("Alex Morgan", new[] { "check-in", "sort", "lead" }),
            ("Avery Brooks", new[] { "check-in", "sort" }),
            ("Casey Rivera", new[] { "check-in", "lead" }),
            ("Jordan Lee", new[] { "sort", "lead" }),
            ("Morgan Reed", new[] { "check-in", "sort" }),
            ("Riley James", new[] { "sort", "lead" })
        };

        var shifts = new List<(Guid Id, string Role)>();
        for (var day = 0; day < 6; day++)
        {
            var start = monday.AddDays(day).AddHours(15);
            AddShift("Morning intake", "check-in", 2, start, 2);
            if (day is 0 or 2 or 4) AddShift("Pantry lead", "lead", 1, start.AddHours(1), 2);
            if (day != 5) AddShift("Sort & stock", "sort", 2, start.AddHours(4), 2);
            if (day is 1 or 3) AddShift("Afternoon intake", "check-in", 2, start.AddHours(6), 2);
        }

        for (var index = 0; index < people.Length; index++)
        {
            var person = people[index];
            var id = Guid.NewGuid();
            db.Members.Add(new RosterMember { Id = id, OrganizationId = demo.Id, Name = person.Item1 });
            db.PeriodMembers.Add(new PeriodMember { OrganizationId = demo.Id, PeriodId = period.Id, MemberId = id });
            db.MemberRoles.AddRange(person.Item2.Select(role => new MemberRole { OrganizationId = demo.Id, MemberId = id, Role = role }));
            for (var day = 0; day < 6; day++)
            {
                if (day == (index + 1) % 6) continue;
                var start = monday.AddDays(day).AddHours(14);
                db.Availability.Add(new AvailabilityWindow
                {
                    Id = Guid.NewGuid(),
                    OrganizationId = demo.Id,
                    PeriodId = period.Id,
                    MemberId = id,
                    StartMinute = ApiInput.Minute(start),
                    EndMinute = ApiInput.Minute(start.AddHours(10))
                });
            }

            for (var shift = 0; shift < shifts.Count; shift++)
            {
                if (!person.Item2.Contains(shifts[shift].Role) || (shift + index) % 3 == 0) continue;
                db.Preferences.Add(new ShiftPreference
                {
                    OrganizationId = demo.Id,
                    PeriodId = period.Id,
                    MemberId = id,
                    ShiftId = shifts[shift].Id,
                    Points = 1 + (shift + 2 * index) % 3
                });
            }
        }

        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateException exception) when (JobEndpoints.IsUniqueViolation(exception))
        {
            db.ChangeTracker.Clear();
            demo = await existing.SingleAsync(token);
        }

        return Result(demo);

        void AddShift(string name, string role, int places, DateTimeOffset start, int hours)
        {
            var id = Guid.NewGuid();
            shifts.Add((id, role));
            db.Shifts.Add(new ShiftDefinition
            {
                Id = id,
                OrganizationId = demo.Id,
                PeriodId = period.Id,
                Name = name,
                StartMinute = ApiInput.Minute(start),
                EndMinute = ApiInput.Minute(start.AddHours(hours))
            });
            db.Requirements.Add(new StaffingRequirement
            {
                OrganizationId = demo.Id,
                PeriodId = period.Id,
                ShiftId = id,
                Role = role,
                Count = places
            });
        }
    }

    private static IResult Result(Organization org) =>
        Results.Created($"/api/organizations/{org.Id}", new OrganizationResponse(org.Id, org.Name, org.IsDemo));
}
