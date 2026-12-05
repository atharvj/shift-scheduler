using System.Net;
using System.Text.Json;
using Microsoft.EntityFrameworkCore;
using ShiftScheduler.Api.Endpoints;
using ShiftScheduler.Scheduling;
using static ShiftScheduler.Api.Tests.TestRequests;

namespace ShiftScheduler.Api.Tests;

public sealed class ShiftEditingTests
{
    [Theory]
    [InlineData(false)]
    [InlineData(true)]
    public async Task ShiftChangesPreservePublishedAndHistoricalDetails(bool legacySnapshot)
    {
        await using var database = new TestDatabase();
        await using var host = database.Host();
        using var organizer = host.Organizer();
        var workflow = await CreateWorkflowAsync(organizer);
        var token = TestContext.Current.CancellationToken;
        using var receipt = await Submit(organizer, workflow);
        var job = await WaitForJob(organizer, Location(receipt));

        if (legacySnapshot)
        {
            await using var db = database.Open();
            var json = await db.Jobs.Where(row => row.Id == job.Id).Select(row => row.InputJson).SingleAsync(token);
            var snapshot = JsonSerializer.Deserialize<SchedulingProblem>(json, ScheduleJson.Options)!;
            var legacy = snapshot with { Shifts = snapshot.Shifts.Select(shift => shift with { Name = null }).ToArray() };
            var updated = JsonSerializer.Serialize(legacy, ScheduleJson.Options);
            await db.Jobs.Where(row => row.Id == job.Id).ExecuteUpdateAsync(rows => rows.SetProperty(row => row.InputJson, updated), token);
        }

        using var published = await Send(organizer, HttpMethod.Post, $"{workflow.Path}/publish", workflow.ETag, new PublishRequest(job.Id));
        var original = await Read<PublicationResponse>(published);
        var editPath = $"{workflow.Path}/shifts/{workflow.ShiftId}";
        var newShift = new DefineShiftRequest("Greeter", Start.AddMinutes(30), Start.AddHours(2), [new("greeting", 1)]);
        using var stranger = host.Organizer("different-organizer");
        using var forbidden = await Send(stranger, HttpMethod.Put, editPath, workflow.ETag, newShift);
        Assert.Equal(HttpStatusCode.NotFound, forbidden.StatusCode);

        using var edited = await Send(organizer, HttpMethod.Put, editPath, workflow.ETag, newShift);
        Assert.Equal("greeting", Assert.Single((await Read<ShiftResponse>(edited)).Requirements).Role);
        using var stale = await Send(organizer, HttpMethod.Put, editPath, workflow.ETag, newShift);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);

        using var history = await organizer.GetAsync($"{workflow.Path}/revisions/{job.Id}", token);
        var oldShift = Assert.Single((await Read<DraftResponse>(history)).Shifts!);
        Assert.Equal("Check-in", oldShift.Name);
        Assert.Equal(Start, oldShift.Start);
        Assert.Equal("desk", Assert.Single(oldShift.Requirements).Role);
        using var latest = await organizer.GetAsync($"{workflow.Path}/published", token);
        var currentPublication = await Read<PublicationResponse>(latest);
        Assert.Equal(original.Id, currentPublication.Id);
        Assert.Equal("Check-in", Assert.Single(currentPublication.Shifts).Name);
        using var calendar = await organizer.GetAsync($"/api/organizations/{workflow.OrganizationId}/calendar.ics", token);
        var ics = await calendar.Content.ReadAsStringAsync(token);
        Assert.Contains("SUMMARY:Check-in", ics);
        Assert.Contains("DTSTART:20270206T150000Z", ics);

        using var pending = await Submit(organizer, workflow with { ETag = ETag(edited) });
        Assert.Equal(ScheduleStatus.Infeasible, (await WaitForJob(organizer, Location(pending))).ResultStatus);
        using var restored = await Send(organizer, HttpMethod.Put, editPath, ETag(edited), newShift with { Requirements = [new("desk", 1)] });
        restored.EnsureSuccessStatusCode();
        using var rerun = await Submit(organizer, workflow with { ETag = ETag(restored) });
        var newJob = await WaitForJob(organizer, Location(rerun));
        using var republished = await Send(organizer, HttpMethod.Post, $"{workflow.Path}/publish", ETag(restored), new PublishRequest(newJob.Id));
        var newPublication = await Read<PublicationResponse>(republished);
        Assert.Equal("Greeter", Assert.Single(newPublication.Shifts).Name);
    }

    [Fact]
    public async Task ChangingTheTimeOfALockedShiftRequiresUnlockingIt()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host();
        using var organizer = host.Organizer();
        var workflow = await CreateWorkflowAsync(organizer);
        using var locked = await Send(organizer, HttpMethod.Put, $"{workflow.Path}/draft", workflow.ETag,
            new SaveDraftRequest([new(workflow.MemberId, workflow.ShiftId, "desk", true)]));
        Assert.Equal(HttpStatusCode.Created, locked.StatusCode);

        var path = $"{workflow.Path}/shifts/{workflow.ShiftId}";
        var edit = new DefineShiftRequest("Check-in", Start.AddMinutes(30), Start.AddHours(2), [new("desk", 1)]);
        using var denied = await Send(organizer, HttpMethod.Put, path, ETag(locked), edit);
        Assert.Equal(HttpStatusCode.Conflict, denied.StatusCode);
        Assert.Contains("Unlock", await denied.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));

        using var unlock = await Send(organizer, HttpMethod.Delete,
            $"{workflow.Path}/locks/{workflow.ShiftId}/{workflow.MemberId}", ETag(locked), new { });
        Assert.Equal(HttpStatusCode.NoContent, unlock.StatusCode);
        using var edited = await Send(organizer, HttpMethod.Put, path, ETag(unlock), edit);
        Assert.Equal(edit.Start, (await Read<ShiftResponse>(edited)).Start);
    }
}
