using System.Security.Claims;
using System.Text.Json;
using Microsoft.Data.SqlClient;
using Microsoft.Data.Sqlite;
using Microsoft.EntityFrameworkCore;
using ShiftScheduler.Api.Data;
using ShiftScheduler.Api.Jobs;
using ShiftScheduler.Optimization;
using ShiftScheduler.Scheduling;

namespace ShiftScheduler.Api.Endpoints;

public sealed record JobReceipt(Guid Id, JobState State, Guid InputRevision);
public sealed record JobResponse(Guid Id, JobState State, Guid InputRevision, string Engine, int? BudgetMilliseconds, int? SolverSeed,
    int? SolverWorkers, DateTimeOffset QueuedAt, DateTimeOffset? StartedAt, DateTimeOffset? FinishedAt, ScheduleStatus? ResultStatus,
    ScheduleStatus? SolverStatus, SolutionSource Source, bool ProvenOptimal, IReadOnlyList<SchedulingIssue> Diagnostics,
    SolverStatistics? SolverStatistics, string? DraftUrl);
public sealed record DraftResponse(Guid JobId, Guid InputRevision, DateTimeOffset CreatedAt, IReadOnlyList<DraftAssignmentResponse> Assignments, ScheduleQuality? Quality = null);
public sealed record DraftAssignmentResponse(Guid MemberId, Guid ShiftId, string Role);
public sealed record WorkloadRow(Guid MemberId, string Name, long AssignmentCount, long AssignedMinutes);

internal static class JobEndpoints
{
    private const string Engine = "hybrid-v1";

    internal static void MapJobEndpoints(this RouteGroupBuilder api)
    {
        var period = api.MapGroup(PeriodEndpoints.PeriodRoute + "/{periodId:guid}").WithTags("Scheduling jobs");
        period.MapPost("/jobs", SubmitJob)
            .WithDescription("Requires the latest period ETag in the If-Match header. Poll the status URL in Location.")
            .Produces<JobReceipt>(202).ProducesValidationProblem()
            .ProducesProblem(404).ProducesProblem(409).ProducesProblem(412).ProducesProblem(428);
        period.MapGet("/jobs", ListJobs).Produces<JobReceipt[]>().ProducesProblem(404);
        period.MapGet("/jobs/{jobId:guid}", ReadJob).Produces<JobResponse>().ProducesProblem(404);
        period.MapPost("/jobs/{jobId:guid}/cancel", CancelJob).Produces(204).ProducesProblem(404).ProducesProblem(409);
        period.MapGet("/draft", ReadLatestDraft).WithTags("Draft schedules").Produces<DraftResponse>().ProducesProblem(404);
        period.MapGet("/jobs/{jobId:guid}/draft", ReadJobDraft).WithTags("Draft schedules").Produces<DraftResponse>().ProducesProblem(404);
        period.MapGet("/draft/workload", ReadWorkload).WithTags("Draft schedules").Produces<WorkloadRow[]>().ProducesProblem(404);
    }

    private static async Task<IResult> SubmitJob(Guid organizationId, Guid periodId, ScheduleJobRequest request,
        ClaimsPrincipal user, HttpRequest http, SchedulingDbContext db, TimeProvider clock, CancellationToken token)
    {
        var period = await db.OwnedPeriod(user, organizationId, periodId, token);
        if (period is null)
        {
            return Results.NotFound();
        }
        if (ApiInput.ReadRevision(http, out var expected) is { } missingRevision)
        {
            return missingRevision;
        }
        if (period.Revision != expected)
        {
            return ApiInput.StaleRevision();
        }
        if (request.BudgetMilliseconds is < 10 or > 30_000)
        {
            return ApiInput.Invalid("budgetMilliseconds", "Use a scheduling budget from 10 to 30000 milliseconds.");
        }

        if (await PeriodJobs(db, organizationId, periodId).AnyAsync(job => job.ActiveSlot != null, token))
        {
            return ActiveJob();
        }

        var snapshot = await ProblemSnapshot.ReadAsync(db, period, token);
        if (!await db.AtRevision(organizationId, periodId, expected).AnyAsync(token))
        {
            return ApiInput.StaleRevision();
        }
        var issues = ProblemValidator.Validate(snapshot);
        if (issues.Count > 0)
        {
            return Results.ValidationProblem(new Dictionary<string, string[]>
            {
                ["schedulingInputs"] = issues.Select(issue => issue.Message).ToArray()
            });
        }

        var job = new SchedulingJob
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            PeriodId = periodId,
            InputRevision = expected,
            Version = Guid.NewGuid(),
            InputJson = JsonSerializer.Serialize(snapshot, ScheduleJson.Options),
            Engine = Engine,
            BudgetMilliseconds = request.BudgetMilliseconds,
            SolverSeed = CpSatScheduler.RandomSeed,
            SolverWorkers = 1,
            QueuedAt = clock.GetUtcNow().ToUnixTimeMilliseconds(),
            State = JobState.Queued,
            ActiveSlot = 1
        };
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (await db.AtRevision(organizationId, periodId, expected)
            .ExecuteUpdateAsync(rows => rows.SetProperty(row => row.Revision, row => row.Revision), token) == 0)
        {
            return ApiInput.StaleRevision();
        }
        if (await PeriodJobs(db, organizationId, periodId).AnyAsync(active => active.ActiveSlot != null, token))
        {
            return ActiveJob();
        }

        db.Jobs.Add(job);
        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateException exception) when (IsUniqueViolation(exception))
        {
            return ActiveJob();
        }
        await transaction.CommitAsync(token);
        return Results.Accepted(JobUrl(organizationId, periodId, job.Id), new JobReceipt(job.Id, job.State, job.InputRevision));
    }

    private static async Task<IResult> ListJobs(Guid organizationId, Guid periodId, ClaimsPrincipal user,
        SchedulingDbContext db, CancellationToken token, int limit = 20)
    {
        if (await db.OwnedPeriod(user, organizationId, periodId, token) is null)
        {
            return Results.NotFound();
        }

        if (limit is < 1 or > 100)
        {
            return ApiInput.Invalid("limit", "Use a job limit between 1 and 100.");
        }

        return Results.Ok(await PeriodJobs(db, organizationId, periodId).OrderByDescending(row => row.QueuedAt)
            .ThenByDescending(row => row.Id).Take(limit)
            .Select(row => new JobReceipt(row.Id, row.State, row.InputRevision)).ToArrayAsync(token));
    }

    private static async Task<IResult> ReadJob(Guid organizationId, Guid periodId, Guid jobId,
        ClaimsPrincipal user, SchedulingDbContext db, CancellationToken token)
    {
        if (await db.OwnedPeriod(user, organizationId, periodId, token) is null)
        {
            return Results.NotFound();
        }
        var job = await PeriodJobs(db, organizationId, periodId).SingleOrDefaultAsync(row => row.Id == jobId, token);
        if (job is null)
        {
            return Results.NotFound();
        }

        var draftUrl = await CurrentDrafts(db, organizationId, periodId).AnyAsync(row => row.JobId == jobId, token)
            ? $"{JobUrl(organizationId, periodId, jobId)}/draft"
            : null;
        return Results.Ok(new JobResponse(job.Id, job.State, job.InputRevision, job.Engine,
            job.Source == SolutionSource.Manual ? null : job.BudgetMilliseconds,
            job.Source == SolutionSource.Manual ? null : job.SolverSeed,
            job.Source == SolutionSource.Manual ? null : job.SolverWorkers, DateTimeOffset.FromUnixTimeMilliseconds(job.QueuedAt), ReadTime(job.StartedAt),
            ReadTime(job.FinishedAt), job.ResultStatus, job.SolverStatus, job.Source, job.ProvenOptimal,
            JsonSerializer.Deserialize<SchedulingIssue[]>(job.DiagnosticsJson, ScheduleJson.Options) ?? [],
            job.SolverStatisticsJson is null ? null :
                JsonSerializer.Deserialize<SolverStatistics>(job.SolverStatisticsJson, ScheduleJson.Options), draftUrl));
    }

    private static async Task<IResult> CancelJob(Guid organizationId, Guid periodId, Guid jobId, ClaimsPrincipal user,
        SchedulingDbContext db, JobSignal signal, TimeProvider clock, CancellationToken token)
    {
        if (await db.OwnedPeriod(user, organizationId, periodId, token) is null)
        {
            return Results.NotFound();
        }

        var jobs = PeriodJobs(db, organizationId, periodId).Where(row => row.Id == jobId);
        var finished = clock.GetUtcNow().ToUnixTimeMilliseconds();
        var version = Guid.NewGuid();
        var diagnostics = JsonSerializer.Serialize(new SchedulingIssue[] { new("cancelled", "The organizer cancelled the job.") }, ScheduleJson.Options);
        if (await jobs.Where(job => job.State == JobState.Queued || job.State == JobState.Running)
            .ExecuteUpdateAsync(rows => rows.SetProperty(job => job.State, JobState.Cancelled)
                .SetProperty(job => job.ActiveSlot, (int?)null).SetProperty(job => job.FinishedAt, finished)
                .SetProperty(job => job.Version, version).SetProperty(job => job.DiagnosticsJson, diagnostics), token) == 1)
        {
            signal.Cancel(jobId);
            return Results.NoContent();
        }

        var state = await jobs.Select(job => (JobState?)job.State).SingleOrDefaultAsync(token);
        return state switch
        {
            null => Results.NotFound(),
            JobState.Cancelled => Results.NoContent(),
            _ => Results.Problem(statusCode: 409, title: "Only queued or running jobs can be cancelled")
        };
    }

    private static Task<IResult> ReadLatestDraft(Guid organizationId, Guid periodId, ClaimsPrincipal user,
        SchedulingDbContext db, CancellationToken token) => ReadDraft(organizationId, periodId, null, user, db, token);

    private static Task<IResult> ReadJobDraft(Guid organizationId, Guid periodId, Guid jobId, ClaimsPrincipal user,
        SchedulingDbContext db, CancellationToken token) => ReadDraft(organizationId, periodId, jobId, user, db, token);

    private static async Task<IResult> ReadDraft(Guid organizationId, Guid periodId, Guid? jobId, ClaimsPrincipal user,
        SchedulingDbContext db, CancellationToken token)
    {
        if (await db.OwnedPeriod(user, organizationId, periodId, token) is null)
        {
            return Results.NotFound();
        }

        var draft = await FindDraftAsync(db, organizationId, periodId, jobId, token);
        if (draft is null)
        {
            return Results.NotFound();
        }
        var assignments = await ReadAssignmentsAsync(db, draft, null, token);
        var validation = await ValidateDraftAsync(db, draft, assignments, token);
        if (!validation.IsValid)
        {
            return Results.Problem(statusCode: 409, title: "Stored assignments no longer pass validation");
        }

        return Results.Ok(new DraftResponse(draft.JobId, draft.InputRevision, DateTimeOffset.FromUnixTimeMilliseconds(draft.CreatedAt),
            assignments, validation.Quality));
    }

    internal static Task<DraftAssignmentResponse[]> ReadAssignmentsAsync(SchedulingDbContext db, ScheduleDraft draft,
        Guid? member, CancellationToken token) =>
        db.Assignments.Where(row => row.OrganizationId == draft.OrganizationId && row.PeriodId == draft.PeriodId &&
            row.JobId == draft.JobId && (member == null || row.MemberId == member))
            .OrderBy(row => row.ShiftId).ThenBy(row => row.Role).ThenBy(row => row.MemberId)
            .Select(row => new DraftAssignmentResponse(row.MemberId, row.ShiftId, row.Role)).ToArrayAsync(token);

    internal static async Task<ScheduleValidation> ValidateDraftAsync(SchedulingDbContext db, ScheduleDraft draft,
        IReadOnlyList<DraftAssignmentResponse> assignments, CancellationToken token)
    {
        var snapshot = await PeriodJobs(db, draft.OrganizationId, draft.PeriodId).Where(row => row.Id == draft.JobId)
            .Select(row => row.InputJson).SingleAsync(token);
        var problem = JsonSerializer.Deserialize<SchedulingProblem>(snapshot, ScheduleJson.Options);
        return ScheduleValidator.Validate(problem, assignments.Select(row =>
            new Assignment(row.MemberId.ToString("D"), row.ShiftId.ToString("D"), row.Role)).ToArray());
    }

    private static async Task<IResult> ReadWorkload(Guid organizationId, Guid periodId, ClaimsPrincipal user,
        SchedulingDbContext db, CancellationToken token)
    {
        if (await db.OwnedPeriod(user, organizationId, periodId, token) is null)
        {
            return Results.NotFound();
        }
        var draft = await FindDraftAsync(db, organizationId, periodId, null, token);
        if (draft is null)
        {
            return Results.NotFound();
        }

        // SqlQuery parameterizes identifiers. This T-SQL query also uses SQLite-compatible syntax.
        var report = await db.Database.SqlQuery<WorkloadRow>($"""
            SELECT r.MemberId, m.Name, CAST(COUNT(a.ShiftId) AS bigint) AS AssignmentCount,
                COALESCE(SUM(s.EndMinute - s.StartMinute), CAST(0 AS bigint)) AS AssignedMinutes
            FROM PeriodMembers AS r
            INNER JOIN Members AS m ON m.OrganizationId = r.OrganizationId AND m.Id = r.MemberId
            LEFT JOIN Assignments AS a ON a.OrganizationId = r.OrganizationId AND a.PeriodId = r.PeriodId
                AND a.MemberId = r.MemberId AND a.JobId = {draft.JobId}
            LEFT JOIN Shifts AS s ON s.OrganizationId = a.OrganizationId AND s.PeriodId = a.PeriodId AND s.Id = a.ShiftId
            WHERE r.OrganizationId = {organizationId} AND r.PeriodId = {periodId}
            GROUP BY r.MemberId, m.Name
            """).OrderBy(row => row.Name).ThenBy(row => row.MemberId).ToArrayAsync(token);
        if (!await db.AtRevision(organizationId, periodId, draft.InputRevision).AnyAsync(token))
        {
            return Results.Problem(statusCode: 409, title: "Scheduling inputs changed during the workload read",
                detail: "Request the workload report for the current draft.");
        }

        return Results.Ok(report);
    }

    internal static Task<ScheduleDraft?> FindDraftAsync(SchedulingDbContext db, Guid org, Guid period, Guid? jobId, CancellationToken token)
    {
        var drafts = CurrentDrafts(db, org, period);
        if (jobId is Guid id)
        {
            drafts = drafts.Where(row => row.JobId == id);
        }

        return drafts.OrderByDescending(row => row.CreatedAt).ThenByDescending(row => row.JobId).FirstOrDefaultAsync(token);
    }

    private static IQueryable<ScheduleDraft> CurrentDrafts(SchedulingDbContext db, Guid org, Guid period) =>
        db.Drafts.Where(row => row.OrganizationId == org && row.PeriodId == period &&
            db.Periods.Any(current => current.OrganizationId == org && current.Id == period && current.Revision == row.InputRevision));

    private static IQueryable<SchedulingJob> PeriodJobs(SchedulingDbContext db, Guid org, Guid period) =>
        db.Jobs.Where(row => row.OrganizationId == org && row.PeriodId == period);

    private static DateTimeOffset? ReadTime(long? milliseconds) =>
        milliseconds is long value ? DateTimeOffset.FromUnixTimeMilliseconds(value) : null;

    private static string JobUrl(Guid org, Guid period, Guid job) => $"{PeriodEndpoints.PeriodUrl(org, period)}/jobs/{job}";

    private static IResult ActiveJob() =>
        Results.Problem(statusCode: 409, title: "This period already has a queued or running job");

    internal static bool IsUniqueViolation(DbUpdateException exception) => exception.InnerException switch
    {
        SqliteException { SqliteExtendedErrorCode: 2067 or 1555 } => true,
        SqlException { Number: 2601 or 2627 } => true,
        _ => false
    };
}
