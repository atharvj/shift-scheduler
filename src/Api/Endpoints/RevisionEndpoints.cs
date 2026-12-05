using System.Security.Claims;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ShiftScheduler.Api.Data;
using ShiftScheduler.Api.Jobs;
using ShiftScheduler.Optimization;
using ShiftScheduler.Scheduling;

namespace ShiftScheduler.Api.Endpoints;

public sealed record AssignmentEdit(Guid MemberId, Guid ShiftId, string Role, bool Locked);
public sealed record SaveDraftRequest(IReadOnlyList<AssignmentEdit> Assignments, Guid? BaseJobId = null);
public sealed record LockResponse(Guid InputRevision, IReadOnlyList<DraftAssignmentResponse> Assignments);
public sealed record RevisionSummary(Guid JobId, Guid InputRevision, DateTimeOffset CreatedAt, SolutionSource Source, DateTimeOffset? PublishedAt);

internal static class RevisionEndpoints
{
    internal static void MapRevisionEndpoints(this RouteGroupBuilder api)
    {
        var period = api.MapGroup(PeriodEndpoints.PeriodRoute + "/{periodId:guid}").WithTags("Schedule revisions");
        period.MapPut("/draft", SaveDraft).Produces<DraftResponse>(201).ProducesValidationProblem().ProducesProblem(409).ProducesProblem(412);
        period.MapGet("/revisions", ListRevisions).Produces<RevisionSummary[]>();
        period.MapGet("/revisions/{jobId:guid}", ReadRevision).Produces<DraftResponse>().ProducesProblem(404);
        period.MapGet("/locks", ReadLocks).Produces<LockResponse>();
        period.MapDelete("/locks/{shiftId:guid}/{memberId:guid}", RemoveLock).Produces(204).ProducesProblem(404).ProducesProblem(412);
    }

    private static async Task<IResult> SaveDraft(Guid organizationId, Guid periodId, SaveDraftRequest request, ClaimsPrincipal user,
        HttpContext http, SchedulingDbContext db, TimeProvider clock, CancellationToken token)
    {
        var period = await db.OwnedPeriod(user, organizationId, periodId, token);
        if (period is null) return Results.NotFound();
        if (ApiInput.ReadRevision(http.Request, out var revision) is { } error) return error;

        if (request.Assignments is null || request.Assignments.Count > PeriodEndpoints.MaxMembers * PeriodEndpoints.MaxShifts ||
            request.Assignments.Any(row => row is null || row.MemberId == Guid.Empty || row.ShiftId == Guid.Empty || !ApiInput.ValidRole(row.Role)))
        {
            return ApiInput.Invalid("assignments", "Provide a list of assignments with a member, shift and role for each position.");
        }

        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (!await MatchPeriodAsync(db, organizationId, periodId, revision, token)) return ApiInput.StaleRevision();

        if (await db.Jobs.AnyAsync(row => row.OrganizationId == organizationId && row.PeriodId == periodId && row.ActiveSlot != null, token))
        {
            return Results.Problem(statusCode: 409, title: "A schedule is being generated",
                detail: "Wait for the job to finish or cancel it before saving manual changes.");
        }

        var latest = await JobEndpoints.FindDraftAsync(db, organizationId, periodId, null, token);
        if (latest?.JobId != request.BaseJobId)
        {
            return Results.Problem(statusCode: 409, title: "The draft is no longer current",
                detail: "Reload the latest revision before saving your changes.");
        }

        var existing = await Locks(db, organizationId, periodId).ToArrayAsync(token);
        var proposed = request.Assignments.Select(row => ToAssignment(row.MemberId, row.ShiftId, row.Role)).ToArray();
        var proposedSet = proposed.ToHashSet();
        var currentLocks = existing.Select(row => ToAssignment(row.MemberId, row.ShiftId, row.Role)).ToHashSet();
        if (!currentLocks.IsSubsetOf(proposedSet))
        {
            return Results.Problem(statusCode: 409, title: "An assignment is locked",
                detail: "Unlock the assignment and reload the draft before moving or removing the member.");
        }

        var requestedLocks = request.Assignments.Where(row => row.Locked)
            .Select(row => ToAssignment(row.MemberId, row.ShiftId, row.Role)).ToHashSet();
        var snapshot = await ProblemSnapshot.ReadAsync(db, period, token) with
        {
            LockedAssignments = requestedLocks.Count == 0 ? null : requestedLocks
                .OrderBy(row => row.ShiftId, StringComparer.Ordinal).ThenBy(row => row.MemberId, StringComparer.Ordinal).ToArray()
        };
        var validation = ScheduleValidator.Validate(snapshot, proposed);
        if (!validation.IsValid)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["assignments"] = validation.Issues.Select(issue => issue.Message).ToArray()
            });
        }

        var nextRevision = revision;
        if (!currentLocks.SetEquals(requestedLocks))
        {
            nextRevision = Guid.NewGuid();
            await db.AtRevision(organizationId, periodId, revision)
                .ExecuteUpdateAsync(rows => rows.SetProperty(row => row.Revision, nextRevision), token);
            db.AssignmentLocks.RemoveRange(existing.Where(row => !requestedLocks.Contains(ToAssignment(row.MemberId, row.ShiftId, row.Role))));
            db.AssignmentLocks.AddRange(request.Assignments.Where(row => row.Locked && !currentLocks.Contains(ToAssignment(row.MemberId, row.ShiftId, row.Role)))
                .Select(row => new AssignmentLock
                {
                    OrganizationId = organizationId,
                    PeriodId = periodId,
                    MemberId = row.MemberId,
                    ShiftId = row.ShiftId,
                    Role = row.Role
                }));
        }

        var stamp = await NextDraftTimeAsync(db, organizationId, periodId, clock.GetUtcNow().ToUnixTimeMilliseconds(), token);
        var job = new SchedulingJob
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            PeriodId = periodId,
            InputRevision = nextRevision,
            Version = Guid.NewGuid(),
            InputJson = JsonSerializer.Serialize(snapshot, ScheduleJson.Options),
            BudgetMilliseconds = 10, // Preserve the existing storage constraint; manual revisions expose no solver budget.
            Engine = "manual-v1",
            State = JobState.Completed,
            ResultStatus = ScheduleStatus.Feasible,
            Source = SolutionSource.Manual,
            QueuedAt = stamp,
            FinishedAt = stamp
        };
        var draft = new ScheduleDraft
        {
            JobId = job.Id,
            OrganizationId = organizationId,
            PeriodId = periodId,
            InputRevision = nextRevision,
            CreatedAt = stamp
        };
        db.Jobs.Add(job);
        db.Drafts.Add(draft);
        db.Assignments.AddRange(request.Assignments.Select(row => new DraftAssignment
        {
            JobId = job.Id,
            OrganizationId = organizationId,
            PeriodId = periodId,
            MemberId = row.MemberId,
            ShiftId = row.ShiftId,
            Role = row.Role
        }));
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);

        ApiInput.SetRevision(http.Response, nextRevision);
        var assignments = request.Assignments.Select(row => new DraftAssignmentResponse(row.MemberId, row.ShiftId, row.Role)).ToArray();
        return Results.Created($"{PeriodEndpoints.PeriodUrl(organizationId, periodId)}/revisions/{job.Id}",
            new DraftResponse(job.Id, nextRevision, DateTimeOffset.FromUnixTimeMilliseconds(stamp), assignments, validation.Quality, ProblemSnapshot.DescribeShifts(snapshot)));
    }

    private static async Task<IResult> ListRevisions(Guid organizationId, Guid periodId, ClaimsPrincipal user, SchedulingDbContext db,
        CancellationToken token, int offset = 0, int limit = 20)
    {
        if (await db.OwnedPeriod(user, organizationId, periodId, token) is null) return Results.NotFound();
        if (offset < 0 || limit is < 1 or > 100) return ApiInput.Invalid("pagination", "Use a nonnegative offset and a limit of 1–100.");

        var rows = await (from draft in db.Drafts
                          where draft.OrganizationId == organizationId && draft.PeriodId == periodId
                          join job in db.Jobs on draft.JobId equals job.Id
                          orderby draft.CreatedAt descending, draft.JobId descending
                          select new
                          {
                              draft.JobId,
                              draft.InputRevision,
                              draft.CreatedAt,
                              job.Source,
                              PublishedAt = db.Publications.Where(row => row.OrganizationId == organizationId && row.PeriodId == periodId &&
                                  row.JobId == draft.JobId).Select(row => (long?)row.PublishedAt).FirstOrDefault()
                          }).Skip(offset).Take(limit).ToArrayAsync(token);

        return Results.Ok(rows.Select(row => new RevisionSummary(row.JobId, row.InputRevision,
            DateTimeOffset.FromUnixTimeMilliseconds(row.CreatedAt), row.Source,
            row.PublishedAt is long stamp ? DateTimeOffset.FromUnixTimeMilliseconds(stamp) : null)));
    }

    private static async Task<IResult> ReadRevision(Guid organizationId, Guid periodId, Guid jobId, ClaimsPrincipal user,
        SchedulingDbContext db, CancellationToken token)
    {
        if (await db.OwnedPeriod(user, organizationId, periodId, token) is null) return Results.NotFound();
        var draft = await db.Drafts.SingleOrDefaultAsync(row =>
            row.OrganizationId == organizationId && row.PeriodId == periodId && row.JobId == jobId, token);
        if (draft is null) return Results.NotFound();

        var assignments = await JobEndpoints.ReadAssignmentsAsync(db, draft, null, token);
        var snapshot = await ProblemSnapshot.ReadStoredAsync(db, draft, token);
        var validation = JobEndpoints.ValidateDraft(snapshot, assignments);
        if (!validation.IsValid)
        {
            return Results.Problem(statusCode: 409, title: "Stored assignments no longer pass validation");
        }

        return Results.Ok(new DraftResponse(jobId, draft.InputRevision, DateTimeOffset.FromUnixTimeMilliseconds(draft.CreatedAt),
            assignments, validation.Quality, await ProblemSnapshot.DescribeShiftsAsync(db, draft, snapshot, token)));
    }

    private static async Task<IResult> ReadLocks(Guid organizationId, Guid periodId, ClaimsPrincipal user, HttpResponse response,
        SchedulingDbContext db, CancellationToken token)
    {
        var period = await db.OwnedPeriod(user, organizationId, periodId, token);
        if (period is null) return Results.NotFound();

        var assignments = await Locks(db, organizationId, periodId).OrderBy(row => row.ShiftId).ThenBy(row => row.MemberId)
            .Select(row => new DraftAssignmentResponse(row.MemberId, row.ShiftId, row.Role)).ToArrayAsync(token);
        if (!await db.AtRevision(organizationId, periodId, period.Revision).AnyAsync(token)) return ApiInput.StaleRevision();

        ApiInput.SetRevision(response, period.Revision);
        return Results.Ok(new LockResponse(period.Revision, assignments));
    }

    private static async Task<IResult> RemoveLock(Guid organizationId, Guid periodId, Guid shiftId, Guid memberId,
        ClaimsPrincipal user, HttpContext http, SchedulingDbContext db, CancellationToken token)
    {
        if (await db.OwnedPeriod(user, organizationId, periodId, token) is null) return Results.NotFound();
        if (ApiInput.ReadRevision(http.Request, out var revision) is { } error) return error;

        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (!await MatchPeriodAsync(db, organizationId, periodId, revision, token)) return ApiInput.StaleRevision();
        if (await Locks(db, organizationId, periodId).Where(row => row.MemberId == memberId && row.ShiftId == shiftId)
            .ExecuteDeleteAsync(token) == 0)
        {
            return Results.NotFound();
        }

        var next = Guid.NewGuid();
        await db.AtRevision(organizationId, periodId, revision).ExecuteUpdateAsync(rows => rows.SetProperty(row => row.Revision, next), token);
        await transaction.CommitAsync(token);
        ApiInput.SetRevision(http.Response, next);
        return Results.NoContent();
    }

    internal static async Task<long> NextDraftTimeAsync(SchedulingDbContext db, Guid org, Guid period, long now, CancellationToken token)
    {
        var latest = await db.Drafts.Where(row => row.OrganizationId == org && row.PeriodId == period)
            .MaxAsync(row => (long?)row.CreatedAt, token);
        return Math.Max(now, (latest ?? -1) + 1);
    }

    private static async Task<bool> MatchPeriodAsync(SchedulingDbContext db, Guid org, Guid period, Guid revision, CancellationToken token) =>
        await db.AtRevision(org, period, revision).ExecuteUpdateAsync(rows => rows.SetProperty(row => row.Revision, row => row.Revision), token) == 1;

    private static IQueryable<AssignmentLock> Locks(SchedulingDbContext db, Guid org, Guid period) =>
        db.AssignmentLocks.Where(row => row.OrganizationId == org && row.PeriodId == period);

    private static Assignment ToAssignment(Guid member, Guid shift, string role) => new(member.ToString("D"), shift.ToString("D"), role);
}
