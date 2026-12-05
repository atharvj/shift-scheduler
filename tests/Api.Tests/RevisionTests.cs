using System.Net;
using System.Net.Http.Json;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Infrastructure;
using Microsoft.EntityFrameworkCore.Migrations;
using ShiftScheduler.Api.Data;
using ShiftScheduler.Api.Endpoints;
using ShiftScheduler.Optimization;
using ShiftScheduler.Scheduling;
using static ShiftScheduler.Api.Tests.TestRequests;

namespace ShiftScheduler.Api.Tests;

public sealed class RevisionTests
{
    [Fact]
    public async Task ManualRevisionPreservesThePublishedScheduleAndLocksTheReplacementForFutureSolves()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host();
        using var organizer = host.Organizer();
        var workflow = await CreateWorkflowAsync(organizer);
        var (alternate, etag) = await AddAlternateAsync(organizer, workflow);
        workflow = workflow with { ETag = etag };
        var token = TestContext.Current.CancellationToken;

        using var initial = await Submit(organizer, workflow);
        var solved = await WaitForJob(organizer, Location(initial));
        using var publication = await Send(organizer, HttpMethod.Post, $"{workflow.Path}/publish", workflow.ETag, new PublishRequest(solved.Id));
        var first = await Read<PublicationResponse>(publication);
        Assert.Equal(workflow.MemberId, Assert.Single(first.Assignments).MemberId);

        var replacement = new AssignmentEdit(alternate, workflow.ShiftId, "desk", true);
        using var saved = await SaveAsync(organizer, workflow, solved.Id, replacement);
        Assert.Equal(HttpStatusCode.Created, saved.StatusCode);
        var edited = await Read<DraftResponse>(saved);
        workflow = workflow with { ETag = ETag(saved) };
        Assert.NotEqual(solved.Id, edited.JobId);
        using var liveResponse = await organizer.GetAsync($"{workflow.Path}/published", token);
        Assert.Equal(first.Id, (await Read<PublicationResponse>(liveResponse)).Id);

        using var historyResponse = await organizer.GetAsync($"{workflow.Path}/revisions", token);
        var history = await Read<RevisionSummary[]>(historyResponse);
        Assert.Collection(history,
            item => { Assert.Equal(SolutionSource.Manual, item.Source); Assert.Equal(edited.JobId, item.JobId); Assert.Null(item.PublishedAt); },
            item => { Assert.Equal(solved.Id, item.JobId); Assert.NotNull(item.PublishedAt); });
        using var originalResponse = await organizer.GetAsync($"{workflow.Path}/revisions/{solved.Id}", token);
        Assert.Equal(workflow.MemberId, Assert.Single((await Read<DraftResponse>(originalResponse)).Assignments).MemberId);

        using var blocked = await SaveAsync(organizer, workflow, edited.JobId, replacement with { MemberId = workflow.MemberId });
        Assert.Equal(HttpStatusCode.Conflict, blocked.StatusCode);
        using var revisedPublication = await Send(organizer, HttpMethod.Post, $"{workflow.Path}/publish", workflow.ETag, new PublishRequest(edited.JobId));
        var second = await Read<PublicationResponse>(revisedPublication);
        Assert.NotEqual(first.Id, second.Id);

        using var next = await Submit(organizer, workflow);
        var regenerated = await WaitForJob(organizer, Location(next));
        Assert.Equal(JobState.Completed, regenerated.State);
        using var nextDraft = await organizer.GetAsync(regenerated.DraftUrl, token);
        Assert.Equal(alternate, Assert.Single((await Read<DraftResponse>(nextDraft)).Assignments).MemberId);

        await using var db = database.Open();
        Assert.Equal(2, await db.Publications.CountAsync(token));
        Assert.Equal(alternate, (await db.AssignmentLocks.SingleAsync(token)).MemberId);
    }

    [Fact]
    public async Task ConcurrentDraftEditsHaveOneWinnerAndInvalidAndUnauthorizedEditsAreRejected()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host(worker: false);
        using var organizer = host.Organizer();
        using var outsider = host.Organizer("different-organizer");
        var workflow = await CreateWorkflowAsync(organizer);
        var edit = new AssignmentEdit(workflow.MemberId, workflow.ShiftId, "desk", false);
        using var draft = await SaveAsync(organizer, workflow, null, edit);
        Assert.Equal(HttpStatusCode.Created, draft.StatusCode);
        var draftId = (await Read<DraftResponse>(draft)).JobId;

        using var denied = await SaveAsync(outsider, workflow, draftId, edit);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        using var invalid = await SaveAsync(organizer, workflow, draftId, edit with { Role = "different-role" });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);
        var responses = await Task.WhenAll(SaveAsync(organizer, workflow, draftId, edit), SaveAsync(organizer, workflow, draftId, edit));
        try
        {
            Assert.Equal(new[] { HttpStatusCode.Created, HttpStatusCode.Conflict }, responses.Select(response => response.StatusCode).Order());
        }
        finally
        {
            foreach (var response in responses) response.Dispose();
        }

        await using var db = database.Open();
        Assert.Equal(2, await db.Drafts.CountAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task AvailabilityConflictExplainsHowToUnlockAndGenerateAgain()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host();
        using var organizer = host.Organizer();
        var workflow = await CreateWorkflowAsync(organizer);
        var (alternate, etag) = await AddAlternateAsync(organizer, workflow);
        workflow = workflow with { ETag = etag };
        var original = new AssignmentEdit(workflow.MemberId, workflow.ShiftId, "desk", true);
        using var saved = await SaveAsync(organizer, workflow, null, original);
        Assert.Equal(HttpStatusCode.Created, saved.StatusCode);
        using var unavailable = await Send(organizer, HttpMethod.Put, workflow.AvailabilityPath, ETag(saved),
            new SubmitAvailabilityRequest([]));
        unavailable.EnsureSuccessStatusCode();
        workflow = workflow with { ETag = ETag(unavailable) };

        using var submitted = await Submit(organizer, workflow);
        var result = await WaitForJob(organizer, Location(submitted));
        Assert.Equal(ScheduleStatus.Infeasible, result.ResultStatus);
        Assert.Contains(result.Diagnostics, issue => issue.Code == "locked_conflict" && issue.Message.Contains("Unlock"));
        using var unlocked = await Send(organizer, HttpMethod.Delete, $"{workflow.Path}/locks/{workflow.ShiftId}/{workflow.MemberId}",
            workflow.ETag, new { });
        Assert.Equal(HttpStatusCode.NoContent, unlocked.StatusCode);

        using var next = await Submit(organizer, workflow with { ETag = ETag(unlocked) });
        var nextJob = await WaitForJob(organizer, Location(next));
        using var response = await organizer.GetAsync(nextJob.DraftUrl, TestContext.Current.CancellationToken);
        Assert.Equal(alternate, Assert.Single((await Read<DraftResponse>(response)).Assignments).MemberId);
    }

    [Fact]
    public async Task FailedManualSaveRollsBackLocksAndTheInputRevision()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host(worker: false, interceptor: new FailAssignmentInsert());
        using var organizer = host.Organizer();
        var workflow = await CreateWorkflowAsync(organizer);
        using var save = await SaveAsync(organizer, workflow, null, new AssignmentEdit(workflow.MemberId, workflow.ShiftId, "desk", true));
        Assert.Equal(HttpStatusCode.InternalServerError, save.StatusCode);

        await using var db = database.Open();
        var token = TestContext.Current.CancellationToken;
        Assert.False(await db.Drafts.AnyAsync(token));
        Assert.False(await db.AssignmentLocks.AnyAsync(token));
        Assert.Equal(Guid.Parse(workflow.ETag.Trim('"')), (await db.Periods.SingleAsync(token)).Revision);
    }

    [Fact]
    public async Task MigrationPreservesAlreadyPublishedDrafts()
    {
        await using var database = new TestDatabase();
        await using var db = database.Open();
        var token = TestContext.Current.CancellationToken;
        var migrator = db.GetService<IMigrator>();
        await migrator.MigrateAsync(db.Database.GetMigrations().Single(name => name.EndsWith("_SchedulePublication")), token);

        var org = new Organization { Id = Guid.NewGuid(), Name = "Upgrade example", OwnerKey = "synthetic" };
        var period = new SchedulingPeriod { Id = Guid.NewGuid(), OrganizationId = org.Id, Name = "Published period", Revision = Guid.NewGuid() };
        var job = new SchedulingJob
        {
            Id = Guid.NewGuid(),
            OrganizationId = org.Id,
            PeriodId = period.Id,
            InputRevision = period.Revision,
            Version = Guid.NewGuid(),
            InputJson = "{}",
            Engine = "hybrid-v1",
            BudgetMilliseconds = 500,
            State = JobState.Completed
        };
        var published = new PublishedSchedule { Id = Guid.NewGuid(), OrganizationId = org.Id, PeriodId = period.Id, JobId = job.Id, PublishedAt = 1 };
        db.AddRange(org, period, job, published, new ScheduleDraft
        {
            JobId = job.Id,
            OrganizationId = org.Id,
            PeriodId = period.Id,
            InputRevision = period.Revision,
            CreatedAt = 1
        });
        await db.SaveChangesAsync(token);
        await migrator.MigrateAsync(cancellationToken: token);
        db.ChangeTracker.Clear();

        Assert.Equal(published.Id, (await db.Publications.SingleAsync(token)).Id);
        Assert.Equal(job.Id, (await db.Drafts.SingleAsync(token)).JobId);
        Assert.Empty(await db.AssignmentLocks.ToArrayAsync(token));
    }

    private static async Task<(Guid Id, string ETag)> AddAlternateAsync(HttpClient organizer, Workflow workflow)
    {
        using var response = await organizer.PostAsJsonAsync($"/api/organizations/{workflow.OrganizationId}/members",
            new RegisterMemberRequest("Alternate member", ["desk"]), TestContext.Current.CancellationToken);
        var member = await Read<MemberResponse>(response);
        using var available = await Send(organizer, HttpMethod.Put, $"{workflow.Path}/members/{member.Id}/availability",
            workflow.ETag, new SubmitAvailabilityRequest([Window]));
        return (member.Id, ETag(available));
    }

    private static Task<HttpResponseMessage> SaveAsync(HttpClient organizer, Workflow workflow, Guid? draft, params AssignmentEdit[] edits) =>
        Send(organizer, HttpMethod.Put, $"{workflow.Path}/draft", workflow.ETag, new SaveDraftRequest(edits, draft));
}
