using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ShiftScheduler.Api.Data;
using ShiftScheduler.Api.Endpoints;
using ShiftScheduler.Optimization;
using ShiftScheduler.Scheduling;

namespace ShiftScheduler.Api.Jobs;

internal sealed class SchedulingWorker(
    IServiceScopeFactory scopes, IScheduleRunner runner, JobSignal signal, TimeProvider clock,
    IConfiguration configuration, ILogger<SchedulingWorker> logger) : BackgroundService
{
    private static readonly TimeSpan PollInterval = TimeSpan.FromMilliseconds(150);

    protected override async Task ExecuteAsync(CancellationToken stoppingToken)
    {
        if (!configuration.GetValue("Jobs:Enabled", true))
        {
            return;
        }

        var recovered = false;
        while (!stoppingToken.IsCancellationRequested)
        {
            try
            {
                if (!recovered)
                {
                    await RecoverAsync(stoppingToken);
                    recovered = true;
                }

                if (await ClaimAsync(stoppingToken) is Guid id)
                {
                    await ExecuteJobAsync(id, stoppingToken);
                    continue;
                }
            }
            catch (OperationCanceledException) when (stoppingToken.IsCancellationRequested)
            {
                break;
            }
            catch (Exception exception)
            {
                logger.LogError("Scheduling queue operation failed with {ExceptionType}.", exception.GetType().Name);
            }

            await Task.Delay(PollInterval, clock, stoppingToken);
        }
    }

    private async Task RecoverAsync(CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SchedulingDbContext>();
        var finished = Now();
        var version = Guid.NewGuid();
        var diagnostics = SerializeIssues([new("interrupted", "The application restarted while the job was running. Submit a new job.")]);
        await db.Jobs.Where(job => job.State == JobState.Running).ExecuteUpdateAsync(rows => rows
            .SetProperty(job => job.State, JobState.Failed).SetProperty(job => job.ActiveSlot, (int?)null)
            .SetProperty(job => job.FinishedAt, finished).SetProperty(job => job.Version, version)
            .SetProperty(job => job.DiagnosticsJson, diagnostics), token);
    }

    private async Task<Guid?> ClaimAsync(CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SchedulingDbContext>();
        var job = await db.Jobs.Where(row => row.State == JobState.Queued)
            .OrderBy(row => row.QueuedAt).ThenBy(row => row.Id).FirstOrDefaultAsync(token);
        if (job is null)
        {
            return null;
        }

        job.Version = Guid.NewGuid();
        job.State = JobState.Running;
        job.StartedAt = Now();
        try
        {
            await db.SaveChangesAsync(token);
            return job.Id;
        }
        catch (DbUpdateConcurrencyException)
        {
            return null;
        }
    }

    private async Task ExecuteJobAsync(Guid jobId, CancellationToken stoppingToken)
    {
        using var cancellation = CancellationTokenSource.CreateLinkedTokenSource(stoppingToken);
        signal.Register(jobId, cancellation);
        try
        {
            var token = cancellation.Token;
            SchedulingJob? snapshot;
            await using (var scope = scopes.CreateAsyncScope())
            {
                var db = scope.ServiceProvider.GetRequiredService<SchedulingDbContext>();
                snapshot = await db.Jobs.AsNoTracking().SingleOrDefaultAsync(job => job.Id == jobId && job.State == JobState.Running, token);
                if (snapshot is null)
                {
                    return;
                }

                if (!await db.AtRevision(snapshot.OrganizationId, snapshot.PeriodId, snapshot.InputRevision).AnyAsync(token))
                {
                    await MarkFailedAsync(jobId, "stale_revision", "Scheduling inputs changed. Submit a job for the current revision.", token);
                    return;
                }
            }

            var problem = JsonSerializer.Deserialize<SchedulingProblem>(snapshot.InputJson, ScheduleJson.Options)
                ?? throw new InvalidDataException("The scheduling job has no input snapshot.");
            var result = await runner.RunAsync(problem, TimeSpan.FromMilliseconds(snapshot.BudgetMilliseconds), token);
            token.ThrowIfCancellationRequested();
            await PersistAsync(snapshot, problem, result, token);
        }
        catch (OperationCanceledException) when (cancellation.IsCancellationRequested)
        {
            // An API cancellation already persisted Cancelled. On shutdown the next start recovers Running jobs.
        }
        catch (DbUpdateConcurrencyException)
        {
            // A concurrent cancel changed the job version. The result transaction rolled back.
        }
        catch (Exception exception)
        {
            logger.LogError("Scheduling job {JobId} failed with {ExceptionType}.", jobId, exception.GetType().Name);
            await MarkFailedAsync(jobId, "job_execution_failed", "The result could not be saved. Retry the job.", stoppingToken);
        }
        finally
        {
            signal.Unregister();
        }
    }

    private async Task PersistAsync(SchedulingJob snapshot, SchedulingProblem problem, HybridResult result, CancellationToken token)
    {
        var selected = result.Selected;
        var hasSchedule = selected.Status is ScheduleStatus.Optimal or ScheduleStatus.Feasible;
        if (hasSchedule)
        {
            var validation = ScheduleValidator.Validate(problem, selected.Assignments);
            if (!validation.IsValid || result.Source == SolutionSource.None)
            {
                await MarkFailedAsync(snapshot.Id, "invalid_assignments", "The generated assignments failed independent validation.", token);
                return;
            }
        }

        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SchedulingDbContext>();
        await using var transaction = await db.Database.BeginTransactionAsync(token);
        var job = await db.Jobs.SingleOrDefaultAsync(row => row.Id == snapshot.Id && row.State == JobState.Running && row.Version == snapshot.Version, token);
        if (job is null)
        {
            return;
        }

        // Lock the matching period row until this result commits, sharing the same gate as edits.
        var revisionMatches = await db.AtRevision(job.OrganizationId, job.PeriodId, job.InputRevision)
            .ExecuteUpdateAsync(rows => rows.SetProperty(row => row.Revision, row => row.Revision), token) == 1;
        if (!revisionMatches)
        {
            Finish(job, JobState.Failed, [new("stale_revision", "Scheduling inputs changed while the job ran. Submit a job for the current revision.")]);
        }
        else
        {
            job.ResultStatus = selected.Status;
            job.SolverStatus = result.SolverStatus;
            job.Source = result.Source;
            job.ProvenOptimal = result.ProvenOptimal;
            job.SolverStatisticsJson = result.SolverStatistics is null ? null : JsonSerializer.Serialize(result.SolverStatistics, ScheduleJson.Options);
            var failure = selected.Status is ScheduleStatus.InvalidInput or ScheduleStatus.SolverError or ScheduleStatus.Incomplete;
            Finish(job, failure ? JobState.Failed : JobState.Completed, selected.Diagnostics);
            if (hasSchedule)
            {
                db.Drafts.Add(new ScheduleDraft
                {
                    JobId = job.Id,
                    OrganizationId = job.OrganizationId,
                    PeriodId = job.PeriodId,
                    InputRevision = job.InputRevision,
                    CreatedAt = await RevisionEndpoints.NextDraftTimeAsync(db, job.OrganizationId, job.PeriodId, Now(), token)
                });

                // A draft is still invisible outside the transaction, including if assignment insertion fails.
                await db.SaveChangesAsync(token);
                db.Assignments.AddRange(selected.Assignments.Select(assignment => new DraftAssignment
                {
                    JobId = job.Id,
                    OrganizationId = job.OrganizationId,
                    PeriodId = job.PeriodId,
                    ShiftId = Guid.Parse(assignment.ShiftId),
                    MemberId = Guid.Parse(assignment.MemberId),
                    Role = assignment.Role
                }));
            }
        }

        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        logger.LogInformation("Scheduling job {JobId} closed as {State} with result {ResultStatus}.", job.Id, job.State, job.ResultStatus);
    }

    private async Task MarkFailedAsync(Guid jobId, string code, string message, CancellationToken token)
    {
        await using var scope = scopes.CreateAsyncScope();
        var db = scope.ServiceProvider.GetRequiredService<SchedulingDbContext>();
        var job = await db.Jobs.SingleOrDefaultAsync(row => row.Id == jobId && row.State == JobState.Running, token);
        if (job is null)
        {
            return;
        }

        Finish(job, JobState.Failed, [new(code, message)]);
        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateConcurrencyException)
        {
            // Cancellation already persisted the winning state.
        }
    }

    private void Finish(SchedulingJob job, JobState state, IReadOnlyList<SchedulingIssue> issues)
    {
        job.State = state;
        job.ActiveSlot = null;
        job.FinishedAt = Now();
        job.Version = Guid.NewGuid();
        job.DiagnosticsJson = SerializeIssues(issues);
    }

    private long Now() => clock.GetUtcNow().ToUnixTimeMilliseconds();

    private static string SerializeIssues(IReadOnlyList<SchedulingIssue> issues) =>
        JsonSerializer.Serialize(issues, ScheduleJson.Options);
}
