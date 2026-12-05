using System.Net;
using Microsoft.EntityFrameworkCore;
using ShiftScheduler.Api.Data;
using ShiftScheduler.Api.Endpoints;
using ShiftScheduler.Optimization;
using ShiftScheduler.Scheduling;
using static ShiftScheduler.Api.Tests.TestRequests;

namespace ShiftScheduler.Api.Tests;

public sealed class WorkflowTests
{
    [Fact]
    public async Task MigratedDatabasePersistsValidatedDraftAndWorkloadAcrossRestart()
    {
        await using var database = new TestDatabase();
        Workflow workflow;
        string jobUrl;
        Guid jobId;
        await using (var host = database.Host())
        {
            using var client = host.Organizer();
            workflow = await CreateWorkflowAsync(client);
            using var accepted = await Submit(client, workflow);
            Assert.Equal(HttpStatusCode.Accepted, accepted.StatusCode);
            var receipt = await Read<JobReceipt>(accepted);
            jobId = receipt.Id;
            jobUrl = Location(accepted);
            var job = await WaitForJob(client, jobUrl);
            Assert.Equal(JobState.Completed, job.State);
            Assert.True(job.ProvenOptimal);
            Assert.Equal(SolutionSource.CpSat, job.Source);
            Assert.Equal(ScheduleStatus.Optimal, job.SolverStatus);
            Assert.Equal(receipt.InputRevision, job.InputRevision);

            await using var db = database.Open();
            var expectedMigrations = db.Database.GetMigrations().ToArray();
            Assert.NotEmpty(expectedMigrations);
            Assert.Equal(expectedMigrations, await db.Database.GetAppliedMigrationsAsync(TestContext.Current.CancellationToken));
            var assignment = await db.Assignments.SingleAsync(TestContext.Current.CancellationToken);
            Assert.Equal((workflow.MemberId, workflow.ShiftId, "desk"), (assignment.MemberId, assignment.ShiftId, assignment.Role));
            var stored = await db.Jobs.SingleAsync(TestContext.Current.CancellationToken);
            Assert.Contains(workflow.MemberId.ToString(), stored.InputJson);
            Assert.Equal(1500, stored.BudgetMilliseconds);
            Assert.Equal(1, stored.SolverWorkers);
        }

        await using var restarted = database.Host();
        using var reconnected = restarted.Organizer();
        using var draftResponse = await reconnected.GetAsync($"{workflow.Path}/draft", TestContext.Current.CancellationToken);
        var draft = await Read<DraftResponse>(draftResponse);
        Assert.Equal(jobId, draft.JobId);
        Assert.Single(draft.Assignments);
        using var workloadResponse = await reconnected.GetAsync($"{workflow.Path}/draft/workload", TestContext.Current.CancellationToken);
        var workloads = await Read<WorkloadRow[]>(workloadResponse);
        Assert.Equal(new WorkloadRow(workflow.MemberId, "Test Member", 1, 60), Assert.Single(workloads));
        Assert.Equal(JobState.Completed, (await WaitForJob(reconnected, jobUrl)).State);
    }

    [Fact]
    public async Task ProvenInfeasibleCompletesWithActionableDiagnosticsAndNoDraft()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host();
        using var client = host.Organizer();
        var workflow = await CreateWorkflowAsync(client, staffing: 2);
        using var accepted = await Submit(client, workflow);
        var job = await WaitForJob(client, Location(accepted));
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(ScheduleStatus.Infeasible, job.ResultStatus);
        Assert.Equal(ScheduleStatus.Infeasible, job.SolverStatus);
        Assert.Equal(SolutionSource.None, job.Source);
        Assert.Contains(job.Diagnostics, issue => issue.Code == "qualified_staff_shortage" && issue.Message.Contains("Only 1"));
        Assert.Null(job.DraftUrl);
        using var draft = await client.GetAsync($"{workflow.Path}/draft", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, draft.StatusCode);
        await using var db = database.Open();
        Assert.False(await db.Drafts.AnyAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task TimeoutFallbackPersistsOnlyACompleteValidatedIncumbent(bool fallback)
    {
        var runner = new DelegateRunner(problem => fallback
            ? new(GreedyScheduler.Solve(problem), SolutionSource.Greedy, ScheduleStatus.Unknown, null)
            : new(new(ScheduleStatus.Unknown, [], [new("timeout", "No schedule within the budget.")]),
                SolutionSource.None, ScheduleStatus.Unknown, null));
        await using var database = new TestDatabase();
        await using var host = database.Host(runner: runner);
        using var client = host.Organizer();
        var workflow = await CreateWorkflowAsync(client);
        using var accepted = await Submit(client, workflow, 10);
        var job = await WaitForJob(client, Location(accepted));
        Assert.Equal(JobState.Completed, job.State);
        Assert.Equal(ScheduleStatus.Unknown, job.SolverStatus);
        Assert.Equal(fallback ? ScheduleStatus.Feasible : ScheduleStatus.Unknown, job.ResultStatus);
        Assert.Equal(fallback ? SolutionSource.Greedy : SolutionSource.None, job.Source);
        Assert.False(job.ProvenOptimal);
        await using var db = database.Open();
        Assert.Equal(fallback, await db.Assignments.AnyAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task WorkerRejectsOutputEvenIfRunnerSuppliedAPassingValidationReport()
    {
        var runner = new DelegateRunner(problem => new(GreedyScheduler.Solve(problem) with { Assignments = [] },
            SolutionSource.Greedy, ScheduleStatus.Unknown, null));
        await using var database = new TestDatabase();
        await using var host = database.Host(runner: runner);
        using var client = host.Organizer();
        var workflow = await CreateWorkflowAsync(client);
        using var accepted = await Submit(client, workflow);
        var job = await WaitForJob(client, Location(accepted));
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("invalid_assignments", Assert.Single(job.Diagnostics).Code);
        await using var db = database.Open();
        Assert.False(await db.Drafts.AnyAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AssignmentFailureRollsBackPreviouslyInsertedDraft()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host(interceptor: new FailAssignmentInsert());
        using var client = host.Organizer();
        var workflow = await CreateWorkflowAsync(client);
        using var accepted = await Submit(client, workflow);
        var job = await WaitForJob(client, Location(accepted));
        Assert.Equal(JobState.Failed, job.State);
        Assert.Equal("job_execution_failed", Assert.Single(job.Diagnostics).Code);
        await using var db = database.Open();
        Assert.False(await db.Drafts.AnyAsync(TestContext.Current.CancellationToken));
        Assert.False(await db.Assignments.AnyAsync(TestContext.Current.CancellationToken));
        Assert.Equal(JobState.Failed, (await db.Jobs.SingleAsync(TestContext.Current.CancellationToken)).State);
    }

    [Fact]
    public async Task ConcurrentMutationsWithOneETagHaveOneWinner()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host();
        using var client = host.Organizer();
        var workflow = await CreateWorkflowAsync(client);
        var request = new DefineShiftRequest("Second shift", Start.AddHours(1), Start.AddHours(2), [new("desk", 1)]);
        var responses = await Task.WhenAll(
            Send(client, HttpMethod.Post, $"{workflow.Path}/shifts", workflow.ETag, request),
            Send(client, HttpMethod.Post, $"{workflow.Path}/shifts", workflow.ETag, request));
        try
        {
            Assert.Equal(new[] { HttpStatusCode.Created, HttpStatusCode.PreconditionFailed }, responses.Select(r => r.StatusCode).Order().ToArray());
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }

        await using var first = database.Open();
        await using var second = database.Open();
        Assert.Equal(2, await first.Shifts.CountAsync(TestContext.Current.CancellationToken));
        var left = await first.Periods.SingleAsync(TestContext.Current.CancellationToken);
        var right = await second.Periods.SingleAsync(TestContext.Current.CancellationToken);
        left.Revision = Guid.NewGuid();
        right.Revision = Guid.NewGuid();
        await first.SaveChangesAsync(TestContext.Current.CancellationToken);
        await Assert.ThrowsAsync<DbUpdateConcurrencyException>(async () => await second.SaveChangesAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task InputChangedDuringSolveDiscardsStaleResultAndAllowsFreshJob()
    {
        var runner = new PausedRunner();
        await using var database = new TestDatabase();
        await using var host = database.Host(runner: runner);
        using var client = host.Organizer();
        var workflow = await CreateWorkflowAsync(client);
        using var accepted = await Submit(client, workflow);
        await runner.Started;
        using var mutation = await Send(client, HttpMethod.Put, workflow.AvailabilityPath, workflow.ETag,
            new SubmitAvailabilityRequest([Window], [new(workflow.ShiftId, 1)]));
        mutation.EnsureSuccessStatusCode();
        runner.Release();
        var stale = await WaitForJob(client, Location(accepted));
        Assert.Equal(JobState.Failed, stale.State);
        Assert.Equal("stale_revision", Assert.Single(stale.Diagnostics).Code);

        using var fresh = await Submit(client, workflow with { ETag = ETag(mutation) });
        var completed = await WaitForJob(client, Location(fresh));
        Assert.Equal(JobState.Completed, completed.State);
        await using var db = database.Open();
        Assert.Equal(completed.Id, (await db.Drafts.SingleAsync(TestContext.Current.CancellationToken)).JobId);
        using var editAgain = await Send(client, HttpMethod.Put, workflow.AvailabilityPath, ETag(mutation), new SubmitAvailabilityRequest([Window]));
        editAgain.EnsureSuccessStatusCode();
        using var noLongerCurrent = await client.GetAsync(completed.DraftUrl, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NotFound, noLongerCurrent.StatusCode);
        Assert.Equal(1, await db.Drafts.CountAsync(TestContext.Current.CancellationToken));
    }

    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task CancelPersistsTerminalStateAndSignalsRunningSolver(bool running)
    {
        var runner = new PausedRunner();
        await using var database = new TestDatabase();
        await using var host = database.Host(worker: running, runner: runner);
        using var client = host.Organizer();
        var workflow = await CreateWorkflowAsync(client);
        using var accepted = await Submit(client, workflow);
        if (running)
        {
            await runner.Started;
        }

        var url = Location(accepted);
        using var cancelled = await client.PostAsync($"{url}/cancel", null, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.NoContent, cancelled.StatusCode);
        if (running)
        {
            await runner.Cancelled;
        }
        Assert.Equal(JobState.Cancelled, (await WaitForJob(client, url)).State);
        await using var db = database.Open();
        Assert.False(await db.Drafts.AnyAsync(TestContext.Current.CancellationToken));
        Assert.Null((await db.Jobs.SingleAsync(TestContext.Current.CancellationToken)).ActiveSlot);
    }

    [Fact]
    public async Task QueuedJobSurvivesRestartAndInterruptedRunningJobBecomesFailed()
    {
        await using var database = new TestDatabase();
        string queuedUrl;
        string interruptedUrl;
        await using (var host = database.Host(worker: false))
        {
            using var client = host.Organizer();
            var queued = await CreateWorkflowAsync(client);
            var interrupted = await CreateWorkflowAsync(client);
            using var first = await Submit(client, queued);
            using var second = await Submit(client, interrupted);
            queuedUrl = Location(first);
            interruptedUrl = Location(second);
            var interruptedId = (await Read<JobReceipt>(second)).Id;

            await using var db = database.Open();
            var simulated = await db.Jobs.SingleAsync(job => job.Id == interruptedId, TestContext.Current.CancellationToken);
            simulated.State = JobState.Running;
            simulated.StartedAt = 1;
            simulated.Version = Guid.NewGuid();
            await db.SaveChangesAsync(TestContext.Current.CancellationToken);
        }

        await using var restarted = database.Host();
        using var organizer = restarted.Organizer();
        var queuedJob = await WaitForJob(organizer, queuedUrl);
        var interruptedJob = await WaitForJob(organizer, interruptedUrl);
        Assert.Equal(JobState.Completed, queuedJob.State);
        Assert.Equal(JobState.Failed, interruptedJob.State);
        Assert.Equal("interrupted", Assert.Single(interruptedJob.Diagnostics).Code);
    }

    [Fact]
    public async Task ConcurrentEnqueuesAreBoundedToOneActiveJobPerPeriod()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host(worker: false);
        using var client = host.Organizer();
        var workflow = await CreateWorkflowAsync(client);
        var responses = await Task.WhenAll(Enumerable.Range(0, 5).Select(_ => Submit(client, workflow)));
        try
        {
            Assert.Single(responses, response => response.StatusCode == HttpStatusCode.Accepted);
            Assert.Equal(4, responses.Count(response => response.StatusCode == HttpStatusCode.Conflict));
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }

        await using var db = database.Open();
        Assert.Equal(1, await db.Jobs.CountAsync(TestContext.Current.CancellationToken));
    }
}
