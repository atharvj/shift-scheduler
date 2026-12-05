using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using ShiftScheduler.Api.Data;
using ShiftScheduler.Scheduling;

namespace ShiftScheduler.Api.Endpoints;

internal static class PeriodEndpoints
{
    internal const string PeriodRoute = "/organizations/{organizationId:guid}/periods";
    internal const int MaxMembers = 250;
    internal const int MaxShifts = 500;

    internal static void MapPeriodEndpoints(this RouteGroupBuilder api)
    {
        var periods = api.MapGroup(PeriodRoute).WithTags("Scheduling periods");
        periods.MapPost("", CreatePeriod).Produces<PeriodResponse>(201).ProducesValidationProblem().ProducesProblem(404);
        periods.MapGet("", ListPeriods).Produces<PeriodResponse[]>().ProducesProblem(404);
        periods.MapGet("/{periodId:guid}", ReadPeriod).Produces<PeriodDetails>().ProducesProblem(404);
        periods.MapGet("/{periodId:guid}/shifts/{shiftId:guid}", ReadShift).WithTags("Shifts")
            .Produces<ShiftResponse>().ProducesProblem(404);
        periods.MapPost("/{periodId:guid}/shifts", DefineShift).WithTags("Shifts")
            .WithDescription("Requires the latest period ETag in the If-Match header.")
            .Produces<ShiftResponse>(201).ProducesValidationProblem().ProducesProblem(404).ProducesProblem(412).ProducesProblem(428);
        periods.MapPut("/{periodId:guid}/shifts/{shiftId:guid}", UpdateShift).WithTags("Shifts")
            .WithDescription("Requires the latest period ETag. Published schedules retain their original shift details.")
            .Produces<ShiftResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(409)
            .ProducesProblem(412).ProducesProblem(428);
        periods.MapGet("/{periodId:guid}/members/{memberId:guid}/availability", ReadAvailability).WithTags("Availability")
            .Produces<AvailabilityResponse>().ProducesProblem(404);
        periods.MapPut("/{periodId:guid}/members/{memberId:guid}/availability", SubmitAvailability).WithTags("Availability")
            .WithDescription("Replaces availability and preferences. Requires the latest period ETag in the If-Match header.")
            .Produces<AvailabilityResponse>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(412).ProducesProblem(428);
    }

    internal static Task<SchedulingPeriod?> OwnedPeriod(this SchedulingDbContext db, ClaimsPrincipal user, Guid organizationId,
        Guid periodId, CancellationToken token)
    {
        var owned = db.OwnedOrganizations(user);
        return db.Periods.AsNoTracking().SingleOrDefaultAsync(period => period.OrganizationId == organizationId && period.Id == periodId &&
            owned.Any(organization => organization.Id == period.OrganizationId), token);
    }

    internal static IQueryable<SchedulingPeriod> AtRevision(this SchedulingDbContext db, Guid organizationId, Guid periodId, Guid revision) =>
        db.Periods.Where(row => row.OrganizationId == organizationId && row.Id == periodId && row.Revision == revision);

    internal static string PeriodUrl(Guid organizationId, Guid periodId) => $"/api/organizations/{organizationId}/periods/{periodId}";

    private static async Task<IResult> CreatePeriod(Guid organizationId, NameRequest request, ClaimsPrincipal user, HttpResponse response,
        SchedulingDbContext db, CancellationToken token)
    {
        if (!await db.OwnsOrganization(user, organizationId, token))
        {
            return Results.NotFound();
        }
        if (!ApiInput.ValidName(request.Name))
        {
            return ApiInput.Invalid("name", "Use a name of 1 to 120 characters.");
        }

        var period = new SchedulingPeriod
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            Name = request.Name.Trim(),
            Revision = Guid.NewGuid()
        };
        db.Periods.Add(period);
        await db.SaveChangesAsync(token);
        ApiInput.SetRevision(response, period.Revision);
        return Results.Created(PeriodUrl(organizationId, period.Id), new PeriodResponse(period.Id, period.Name, period.Revision));
    }

    private static async Task<IResult> ListPeriods(Guid organizationId, ClaimsPrincipal user, SchedulingDbContext db, CancellationToken token,
        int offset = 0, int limit = 50)
    {
        if (!await db.OwnsOrganization(user, organizationId, token))
        {
            return Results.NotFound();
        }
        if (offset < 0 || limit is < 1 or > 100)
        {
            return ApiInput.Invalid("pagination", "Use an offset of at least zero and a limit of 1 to 100.");
        }

        return Results.Ok(await db.Periods.Where(period => period.OrganizationId == organizationId).OrderBy(period => period.Id)
            .Skip(offset).Take(limit).Select(period => new PeriodResponse(period.Id, period.Name, period.Revision)).ToArrayAsync(token));
    }

    private static async Task<IResult> ReadPeriod(Guid organizationId, Guid periodId, ClaimsPrincipal user, HttpResponse response,
        SchedulingDbContext db, CancellationToken token)
    {
        var period = await db.OwnedPeriod(user, organizationId, periodId, token);
        if (period is null)
        {
            return Results.NotFound();
        }

        var details = await LoadPeriodDetailsAsync(db, period, token);
        var responded = await db.PeriodMembers.Where(row => row.OrganizationId == organizationId && row.PeriodId == periodId)
            .Select(row => row.MemberId).ToArrayAsync(token);
        if (!await db.AtRevision(organizationId, periodId, period.Revision).AnyAsync(token))
        {
            return Results.Problem(statusCode: 409, title: "Scheduling inputs changed during this read", detail: "Fetch the period again.");
        }

        ApiInput.SetRevision(response, period.Revision);
        return Results.Ok(details with { RespondedMemberIds = responded });
    }

    internal static async Task<PeriodDetails> LoadPeriodDetailsAsync(SchedulingDbContext db, SchedulingPeriod period, CancellationToken token)
    {
        var shifts = await db.Shifts.Where(row => row.OrganizationId == period.OrganizationId && row.PeriodId == period.Id)
            .OrderBy(row => row.StartMinute).ThenBy(row => row.Id).ToArrayAsync(token);
        var requirements = await db.Requirements.Where(row => row.OrganizationId == period.OrganizationId && row.PeriodId == period.Id && !row.IsRetired)
            .OrderBy(row => row.Role).ToArrayAsync(token);
        var roles = requirements.ToLookup(row => row.ShiftId, row => new RoleRequirement(row.Role, row.Count));
        return new(period.Id, period.Name, period.Revision, shifts.Select(row => ToShiftResponse(row, roles[row.Id])).ToArray());
    }

    private static async Task<IResult> ReadShift(Guid organizationId, Guid periodId, Guid shiftId, ClaimsPrincipal user,
        SchedulingDbContext db, CancellationToken token)
    {
        if (await db.OwnedPeriod(user, organizationId, periodId, token) is null)
        {
            return Results.NotFound();
        }

        var shift = await db.Shifts.SingleOrDefaultAsync(row => row.OrganizationId == organizationId && row.PeriodId == periodId && row.Id == shiftId, token);
        if (shift is null)
        {
            return Results.NotFound();
        }

        var requirements = await db.Requirements.Where(row => row.OrganizationId == organizationId && row.PeriodId == periodId && row.ShiftId == shiftId && !row.IsRetired)
            .OrderBy(row => row.Role).Select(row => new RoleRequirement(row.Role, row.Count)).ToArrayAsync(token);
        return Results.Ok(ToShiftResponse(shift, requirements));
    }

    private static async Task<IResult> DefineShift(Guid organizationId, Guid periodId, DefineShiftRequest request, ClaimsPrincipal user,
        HttpContext http, SchedulingDbContext db, CancellationToken token)
    {
        if (await db.OwnedPeriod(user, organizationId, periodId, token) is null)
        {
            return Results.NotFound();
        }
        if (ApiInput.ReadRevision(http.Request, out var expected) is { } missingRevision)
        {
            return missingRevision;
        }
        if (ValidateShift(request) is { } invalid) return invalid;

        var revision = Guid.NewGuid();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (await db.AtRevision(organizationId, periodId, expected)
            .ExecuteUpdateAsync(rows => rows.SetProperty(row => row.Revision, revision), token) == 0)
        {
            return ApiInput.StaleRevision();
        }

        if (await db.Shifts.CountAsync(row => row.OrganizationId == organizationId && row.PeriodId == periodId, token) >= MaxShifts)
        {
            return ApiInput.Invalid("shift", $"A period supports up to {MaxShifts} shifts.");
        }

        var shift = new ShiftDefinition
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            PeriodId = periodId,
            Name = request.Name.Trim(),
            StartMinute = ApiInput.Minute(request.Start),
            EndMinute = ApiInput.Minute(request.End)
        };
        db.Shifts.Add(shift);
        db.Requirements.AddRange(request.Requirements.Select(role => new StaffingRequirement
        {
            OrganizationId = organizationId,
            PeriodId = periodId,
            ShiftId = shift.Id,
            Role = role.Role,
            Count = role.Count
        }));
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        ApiInput.SetRevision(http.Response, revision);
        return Results.Created($"{PeriodUrl(organizationId, periodId)}/shifts/{shift.Id}", ToShiftResponse(shift, request.Requirements));
    }

    private static async Task<IResult> UpdateShift(Guid organizationId, Guid periodId, Guid shiftId, DefineShiftRequest request,
        ClaimsPrincipal user, HttpContext http, SchedulingDbContext db, CancellationToken token)
    {
        if (await db.OwnedPeriod(user, organizationId, periodId, token) is null) return Results.NotFound();
        if (ApiInput.ReadRevision(http.Request, out var expected) is { } missingRevision) return missingRevision;
        if (ValidateShift(request) is { } invalid) return invalid;

        var revision = Guid.NewGuid();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (await db.AtRevision(organizationId, periodId, expected)
            .ExecuteUpdateAsync(rows => rows.SetProperty(row => row.Revision, revision), token) != 1)
        {
            return ApiInput.StaleRevision();
        }

        var shift = await db.Shifts.SingleOrDefaultAsync(row =>
            row.OrganizationId == organizationId && row.PeriodId == periodId && row.Id == shiftId, token);
        if (shift is null) return Results.NotFound();

        var existing = await db.Requirements.Where(row =>
            row.OrganizationId == organizationId && row.PeriodId == periodId && row.ShiftId == shiftId).ToArrayAsync(token);
        var start = ApiInput.Minute(request.Start);
        var end = ApiInput.Minute(request.End);
        var active = existing.Where(row => !row.IsRetired).Select(row => new RoleRequirement(row.Role, row.Count)).ToHashSet();
        if ((start != shift.StartMinute || end != shift.EndMinute || !active.SetEquals(request.Requirements)) &&
            await db.AssignmentLocks.AnyAsync(row =>
                row.OrganizationId == organizationId && row.PeriodId == periodId && row.ShiftId == shiftId, token))
        {
            return Results.Problem(statusCode: 409, detail: "Unlock this shift's assignments before changing its time or staffing.");
        }

        var name = request.Name.Trim();
        if (name != shift.Name)
        {
            // Earlier job snapshots did not store a display name.
            shift.OriginalName ??= shift.Name;
            shift.Name = name;
        }
        shift.StartMinute = start;
        shift.EndMinute = end;

        var requested = request.Requirements.ToDictionary(row => row.Role, row => row.Count, StringComparer.Ordinal);
        foreach (var requirement in existing)
        {
            // Historical assignments still reference these role rows.
            requirement.IsRetired = !requested.Remove(requirement.Role, out var count);
            if (!requirement.IsRetired) requirement.Count = count;
        }
        db.Requirements.AddRange(requested.Select(role => new StaffingRequirement
        {
            OrganizationId = organizationId,
            PeriodId = periodId,
            ShiftId = shiftId,
            Role = role.Key,
            Count = role.Value
        }));
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        ApiInput.SetRevision(http.Response, revision);
        return Results.Ok(ToShiftResponse(shift, request.Requirements));
    }

    private static IResult? ValidateShift(DefineShiftRequest request)
    {
        if (!ApiInput.ValidName(request.Name) || !ApiInput.ValidWindow(request.Start, request.End) ||
            request.End - request.Start > TimeSpan.FromDays(7) || request.Requirements is not { Count: > 0 and <= 12 } ||
            request.Requirements.Any(role => role is null || !ApiInput.ValidRole(role.Role) || role.Count is < 1 or > MaxMembers) ||
            request.Requirements.Select(role => role.Role).Distinct(StringComparer.Ordinal).Count() != request.Requirements.Count)
        {
            return ApiInput.Invalid("shift", "Use a name, a whole-minute interval up to seven days, and 1 to 12 distinct staffing roles with counts of 1 to 250.");
        }
        return null;
    }

    private static ShiftResponse ToShiftResponse(ShiftDefinition shift, IEnumerable<RoleRequirement> requirements) =>
        new(shift.Id, shift.Name, ApiInput.FromMinute(shift.StartMinute), ApiInput.FromMinute(shift.EndMinute), requirements.ToArray());

    private static async Task<IResult> ReadAvailability(Guid organizationId, Guid periodId, Guid memberId, ClaimsPrincipal user,
        HttpResponse response, SchedulingDbContext db, CancellationToken token)
    {
        var period = await db.OwnedPeriod(user, organizationId, periodId, token);
        if (period is null || !await db.PeriodMembers.AnyAsync(row =>
            row.OrganizationId == organizationId && row.PeriodId == periodId && row.MemberId == memberId, token))
        {
            return Results.NotFound();
        }

        var availability = await LoadAvailabilityAsync(db, period, memberId, token);
        if (!await db.AtRevision(organizationId, periodId, period.Revision).AnyAsync(token))
        {
            return Results.Problem(statusCode: 409, title: "Scheduling inputs changed during this read", detail: "Fetch availability again.");
        }

        ApiInput.SetRevision(response, period.Revision);
        return Results.Ok(availability);
    }

    internal static async Task<AvailabilityResponse> LoadAvailabilityAsync(SchedulingDbContext db, SchedulingPeriod period, Guid memberId,
        CancellationToken token)
    {
        var windows = await AvailabilityRows(db, period.OrganizationId, period.Id, memberId).OrderBy(row => row.StartMinute).ToArrayAsync(token);
        var preferences = await PreferenceRows(db, period.OrganizationId, period.Id, memberId)
            .Select(row => new PreferenceInput(row.ShiftId, row.Points)).ToArrayAsync(token);
        var submitted = windows.Length > 0 || preferences.Length > 0 ||
            await db.PeriodMembers.AnyAsync(row => row.OrganizationId == period.OrganizationId && row.PeriodId == period.Id &&
                row.MemberId == memberId, token);
        return new(memberId, windows.Select(row => new TimeWindow(ApiInput.FromMinute(row.StartMinute),
            ApiInput.FromMinute(row.EndMinute))).ToArray(), preferences, period.Revision, submitted);
    }

    private static async Task<IResult> SubmitAvailability(Guid organizationId, Guid periodId, Guid memberId, SubmitAvailabilityRequest request,
        ClaimsPrincipal user, HttpContext http, SchedulingDbContext db, CancellationToken token)
    {
        if (await db.OwnedPeriod(user, organizationId, periodId, token) is null ||
            !await db.Members.AnyAsync(row => row.OrganizationId == organizationId && row.Id == memberId, token))
        {
            return Results.NotFound();
        }
        return await SaveAvailabilityAsync(organizationId, periodId, memberId, request, http, db, null, token);
    }

    internal static async Task<IResult> SaveAvailabilityAsync(Guid organizationId, Guid periodId, Guid memberId,
        SubmitAvailabilityRequest request, HttpContext http, SchedulingDbContext db, Guid? memberAccountId, CancellationToken token)
    {
        if (ApiInput.ReadRevision(http.Request, out var expected) is { } missingRevision)
        {
            return missingRevision;
        }

        var preferences = request.Preferences ?? [];
        if (request.Windows is null || request.Windows.Count > 64 ||
            request.Windows.Any(window => window is null || !ApiInput.ValidWindow(window.Start, window.End)) ||
            request.Windows.Distinct().Count() != request.Windows.Count ||
            preferences.Count > MaxShifts || preferences.Any(item => item is null || item.Points is < 0 or > Member.MaxPreferencePoints) ||
            preferences.Select(item => item.ShiftId).Distinct().Count() != preferences.Count)
        {
            return ApiInput.Invalid("availability", "Use up to 64 distinct whole-minute windows and one 0–3 preference per shift.");
        }

        var preferenceIds = preferences.Select(item => item.ShiftId).ToArray();
        if (preferenceIds.Length > 0 && await db.Shifts.CountAsync(row =>
            row.OrganizationId == organizationId && row.PeriodId == periodId && preferenceIds.Contains(row.Id), token) != preferenceIds.Length)
        {
            return ApiInput.Invalid("preferences", "Every preference must refer to a shift in this period.");
        }

        var revision = Guid.NewGuid();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (memberAccountId is Guid accountId && await db.MemberAccess.Where(row =>
                row.OrganizationId == organizationId && row.MemberId == memberId && row.AccountId == accountId)
            .ExecuteUpdateAsync(rows => rows.SetProperty(row => row.GrantedAt, row => row.GrantedAt), token) == 0)
        {
            return Results.NotFound();
        }
        if (await db.AtRevision(organizationId, periodId, expected)
            .ExecuteUpdateAsync(rows => rows.SetProperty(row => row.Revision, revision), token) == 0)
        {
            return ApiInput.StaleRevision();
        }

        var roster = db.PeriodMembers.Where(row => row.OrganizationId == organizationId && row.PeriodId == periodId);
        if (!await roster.AnyAsync(row => row.MemberId == memberId, token))
        {
            if (await roster.CountAsync(token) >= MaxMembers)
            {
                return ApiInput.Invalid("member", $"A period supports up to {MaxMembers} members.");
            }
            db.PeriodMembers.Add(new PeriodMember { OrganizationId = organizationId, PeriodId = periodId, MemberId = memberId });
        }

        await ReplaceAvailability(db, organizationId, periodId, memberId, request.Windows, preferences, token);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        ApiInput.SetRevision(http.Response, revision);
        return Results.Ok(new AvailabilityResponse(memberId, request.Windows, preferences, revision, Submitted: true));
    }

    private static async Task ReplaceAvailability(SchedulingDbContext db, Guid organizationId, Guid periodId, Guid memberId,
        IReadOnlyList<TimeWindow> windows, IReadOnlyList<PreferenceInput> preferences, CancellationToken token)
    {
        var desiredWindows = windows.Select(window => (Start: ApiInput.Minute(window.Start), End: ApiInput.Minute(window.End))).ToHashSet();
        foreach (var existing in await AvailabilityRows(db, organizationId, periodId, memberId).ToArrayAsync(token))
        {
            if (!desiredWindows.Remove((existing.StartMinute, existing.EndMinute)))
            {
                db.Availability.Remove(existing);
            }
        }
        db.Availability.AddRange(desiredWindows.Select(window => new AvailabilityWindow
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            PeriodId = periodId,
            MemberId = memberId,
            StartMinute = window.Start,
            EndMinute = window.End
        }));

        var desiredPreferences = preferences.ToDictionary(item => item.ShiftId, item => item.Points);
        foreach (var existing in await PreferenceRows(db, organizationId, periodId, memberId).ToArrayAsync(token))
        {
            if (desiredPreferences.Remove(existing.ShiftId, out var points))
            {
                existing.Points = points;
            }
            else
            {
                db.Preferences.Remove(existing);
            }
        }
        db.Preferences.AddRange(desiredPreferences.Select(item => new ShiftPreference
        {
            OrganizationId = organizationId,
            PeriodId = periodId,
            MemberId = memberId,
            ShiftId = item.Key,
            Points = item.Value
        }));
    }

    private static IQueryable<AvailabilityWindow> AvailabilityRows(SchedulingDbContext db, Guid org, Guid period, Guid member) =>
        db.Availability.Where(row => row.OrganizationId == org && row.PeriodId == period && row.MemberId == member);

    private static IQueryable<ShiftPreference> PreferenceRows(SchedulingDbContext db, Guid org, Guid period, Guid member) =>
        db.Preferences.Where(row => row.OrganizationId == org && row.PeriodId == period && row.MemberId == member);
}
