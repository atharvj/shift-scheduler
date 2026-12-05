using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.AspNetCore.Mvc;
using Microsoft.EntityFrameworkCore;
using ShiftScheduler.Api.Data;
using ShiftScheduler.Api.Endpoints;
using ShiftScheduler.Scheduling;
using static ShiftScheduler.Api.Tests.TestRequests;

namespace ShiftScheduler.Api.Tests;

public sealed class SecurityAndConstraintsTests
{
    [Fact]
    public async Task OrganizationBoundaryHidesDataAndRejectsCrossTenantMutations()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host();
        using var first = host.Organizer();
        using var second = host.Organizer("Organizer-one");
        var protectedWorkflow = await CreateWorkflowAsync(first);
        var other = await CreateWorkflowAsync(second);

        using var queued = await Submit(first, protectedWorkflow);
        var jobUrl = Location(queued);
        Assert.Equal(JobState.Completed, (await WaitForJob(first, jobUrl)).State);
        using var periods = await second.GetAsync(protectedWorkflow.Path, TestContext.Current.CancellationToken);
        using var job = await second.GetAsync(jobUrl, TestContext.Current.CancellationToken);
        using var draft = await second.GetAsync($"{protectedWorkflow.Path}/draft", TestContext.Current.CancellationToken);
        using var workload = await second.GetAsync($"{protectedWorkflow.Path}/draft/workload", TestContext.Current.CancellationToken);
        using var cancel = await second.PostAsync($"{jobUrl}/cancel", null, TestContext.Current.CancellationToken);
        using var mutate = await Send(second, HttpMethod.Put, protectedWorkflow.AvailabilityPath, protectedWorkflow.ETag,
            new SubmitAvailabilityRequest([Window]));
        using var mismatchedMember = await Send(second, HttpMethod.Put,
            $"{other.Path}/members/{protectedWorkflow.MemberId}/availability", other.ETag, new SubmitAvailabilityRequest([Window]));
        using var mismatchedPreference = await Send(second, HttpMethod.Put, other.AvailabilityPath, other.ETag,
            new SubmitAvailabilityRequest([Window], [new(protectedWorkflow.ShiftId, 3)]));
        Assert.All(new[] { periods, job, draft, workload, cancel, mutate, mismatchedMember },
            response => Assert.Equal(HttpStatusCode.NotFound, response.StatusCode));
        Assert.Equal(HttpStatusCode.BadRequest, mismatchedPreference.StatusCode);

        using var guest = host.CreateClient();
        using var unauthorized = await guest.GetAsync(protectedWorkflow.Path, TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, unauthorized.StatusCode);
    }

    [Fact]
    public async Task DevelopmentHeaderCannotAuthenticateInProduction()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host(worker: false, environment: "Production");
        using var client = host.Organizer();
        using var denied = await client.GetAsync("/api/organizations", TestContext.Current.CancellationToken);
        Assert.Equal(HttpStatusCode.Unauthorized, denied.StatusCode);
    }

    [Fact]
    public async Task ApiValidatesInputAndRequiresAnExplicitPeriodRevision()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host();
        using var client = host.Organizer();
        var workflow = await CreateWorkflowAsync(client);
        using var missing = await Send(client, HttpMethod.Put, workflow.AvailabilityPath, null, new SubmitAvailabilityRequest([Window]));
        using var stale = await Send(client, HttpMethod.Put, workflow.AvailabilityPath, $"\"{Guid.NewGuid()}\"", new SubmitAvailabilityRequest([Window]));
        using var invalidBudget = await Submit(client, workflow, 0);
        using var invalidShift = await Send(client, HttpMethod.Post, $"{workflow.Path}/shifts", workflow.ETag,
            new DefineShiftRequest("Bad", Start.AddHours(1), Start, [new("desk", 1)]));

        using var malformed = new HttpRequestMessage(HttpMethod.Post, $"{workflow.Path}/shifts")
        {
            Content = new StringContent("""
                {"name":"No offset","start":"2027-02-06T15:00:00","end":"2027-02-06T16:00:00Z","requirements":[{"role":"desk","count":1}]}
                """, Encoding.UTF8, "application/json")
        };
        malformed.Headers.TryAddWithoutValidation("If-Match", workflow.ETag);
        using var malformedResponse = await client.SendAsync(malformed, TestContext.Current.CancellationToken);
        Assert.Equal((HttpStatusCode)428, missing.StatusCode);
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        Assert.All(new[] { invalidBudget, invalidShift, malformedResponse }, response => Assert.Equal(HttpStatusCode.BadRequest, response.StatusCode));
        Assert.NotNull(await malformedResponse.Content.ReadFromJsonAsync<ProblemDetails>(cancellationToken: TestContext.Current.CancellationToken));

        using var openApi = await client.GetAsync("/openapi/v1.json", TestContext.Current.CancellationToken);
        openApi.EnsureSuccessStatusCode();
        Assert.Contains("/draft/workload", await openApi.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
    }

    [Fact]
    public async Task DatabaseRejectsCrossOrganizationReferencesDuplicateWindowsAndInvalidStaffing()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host(worker: false);
        using var first = host.Organizer();
        using var second = host.Organizer("different-owner");
        var workflow = await CreateWorkflowAsync(first);
        var other = await CreateWorkflowAsync(second);
        var token = TestContext.Current.CancellationToken;

        await using (var db = database.Open())
        {
            db.PeriodMembers.Add(new PeriodMember
            {
                OrganizationId = workflow.OrganizationId,
                PeriodId = workflow.PeriodId,
                MemberId = other.MemberId
            });
            await Assert.ThrowsAsync<DbUpdateException>(async () => await db.SaveChangesAsync(token));
        }
        await using (var db = database.Open())
        {
            var window = await db.Availability.SingleAsync(row => row.MemberId == workflow.MemberId, token);
            db.Availability.Add(new AvailabilityWindow
            {
                Id = Guid.NewGuid(),
                OrganizationId = workflow.OrganizationId,
                PeriodId = workflow.PeriodId,
                MemberId = workflow.MemberId,
                StartMinute = window.StartMinute,
                EndMinute = window.EndMinute
            });
            await Assert.ThrowsAsync<DbUpdateException>(async () => await db.SaveChangesAsync(token));
        }
        await using (var db = database.Open())
        {
            db.Requirements.Add(new StaffingRequirement
            {
                OrganizationId = workflow.OrganizationId,
                PeriodId = workflow.PeriodId,
                ShiftId = workflow.ShiftId,
                Role = "invalid-role",
                Count = 0
            });
            await Assert.ThrowsAsync<DbUpdateException>(async () => await db.SaveChangesAsync(token));
        }

        await using var verified = database.Open();
        Assert.Equal(2, await verified.PeriodMembers.CountAsync(token));
        Assert.Equal(2, await verified.Availability.CountAsync(token));
        Assert.Equal(2, await verified.Requirements.CountAsync(token));
    }
}
