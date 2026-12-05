using System.Net;
using System.Net.Http.Json;
using System.Text;
using Microsoft.EntityFrameworkCore;
using ShiftScheduler.Api.Data;
using ShiftScheduler.Api.Endpoints;
using static ShiftScheduler.Api.Tests.TestRequests;

namespace ShiftScheduler.Api.Tests;

public sealed class PublicationTests
{
    [Fact]
    public async Task PublicationShowsMembersOnlyTheirAssignmentsAndSurvivesInputChanges()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host();
        using var organizer = host.Organizer();
        using var volunteer = host.CreateClient();
        var workflow = await CreateWorkflowAsync(organizer, staffing: 2);
        var token = TestContext.Current.CancellationToken;
        var organizationPath = $"/api/organizations/{workflow.OrganizationId}";
        using var secondResponse = await organizer.PostAsJsonAsync($"{organizationPath}/members", new RegisterMemberRequest("Second, member; " + new string('é', 54), ["desk"]), token);
        var second = await Read<MemberResponse>(secondResponse);
        using var available = await Send(organizer, HttpMethod.Put, $"{workflow.Path}/members/{second.Id}/availability",
            workflow.ETag, new SubmitAvailabilityRequest([Window]));
        workflow = workflow with { ETag = ETag(available) };

        using var issued = await organizer.PostAsync($"{organizationPath}/members/{workflow.MemberId}/invitations", null, token);
        var link = await Read<InvitationLink>(issued);
        await AccountTests.RegisterAsync(volunteer, new("published-volunteer", "synthetic-test-password"));
        using var accepted = await AccountTests.PostVerifiedAsync(volunteer, "/api/member/invitations/redeem",
            new InvitationRequest(link.Path.Split('#')[1]));
        Assert.Equal(HttpStatusCode.OK, accepted.StatusCode);

        using var receipt = await Submit(organizer, workflow);
        var job = await WaitForJob(organizer, Location(receipt));
        Assert.Equal(JobState.Completed, job.State);
        var memberPath = $"/api/member/organizations/{workflow.OrganizationId}/periods/{workflow.PeriodId}";
        using var before = await volunteer.GetAsync(memberPath, token);
        Assert.Null((await Read<MemberPeriodResponse>(before)).Published);
        using var denied = await AccountTests.SendVerifiedAsync(volunteer, HttpMethod.Post, $"{workflow.Path}/publish",
            new PublishRequest(job.Id), workflow.ETag);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);

        using var publish = await Send(organizer, HttpMethod.Post, $"{workflow.Path}/publish", workflow.ETag, new PublishRequest(job.Id));
        var publicSchedule = await Read<PublicationResponse>(publish);
        Assert.Equal(HttpStatusCode.Created, publish.StatusCode);
        Assert.Equal(2, publicSchedule.Assignments.Count);
        using var repeated = await Send(organizer, HttpMethod.Post, $"{workflow.Path}/publish", workflow.ETag, new PublishRequest(job.Id));
        Assert.Equal(publicSchedule.Id, (await Read<PublicationResponse>(repeated)).Id);
        using var memberView = await volunteer.GetAsync(memberPath, token);
        var memberSchedule = (await Read<MemberPeriodResponse>(memberView)).Published;
        Assert.NotNull(memberSchedule);
        Assert.Equal(workflow.MemberId, Assert.Single(memberSchedule.Assignments).MemberId);

        using var orgCalendar = await organizer.GetAsync($"{organizationPath}/calendar.ics", token);
        Assert.Equal(HttpStatusCode.OK, orgCalendar.StatusCode);
        Assert.Equal("text/calendar", orgCalendar.Content.Headers.ContentType?.MediaType);
        Assert.Equal("organization-schedule.ics", orgCalendar.Content.Headers.ContentDisposition?.FileName);
        var calendar = await orgCalendar.Content.ReadAsStringAsync(token);
        Assert.StartsWith("BEGIN:VCALENDAR\r\n", calendar);
        Assert.Contains("BEGIN:VEVENT\r\n", calendar);
        Assert.Contains("Second\\, member\\;", calendar);
        Assert.All(calendar.Split("\r\n"), line => Assert.True(Encoding.UTF8.GetByteCount(line) <= 75));
        using var privateCalendar = await volunteer.GetAsync($"/api/member/organizations/{workflow.OrganizationId}/calendar.ics", token);
        Assert.Equal(HttpStatusCode.OK, privateCalendar.StatusCode);
        Assert.Contains("DESCRIPTION:desk", await privateCalendar.Content.ReadAsStringAsync(token));
        Assert.DoesNotContain("Second", await privateCalendar.Content.ReadAsStringAsync(token));
        using var unauthorizedCalendar = await volunteer.GetAsync($"{organizationPath}/calendar.ics", token);
        Assert.Equal(HttpStatusCode.NotFound, unauthorizedCalendar.StatusCode);

        using var edited = await Send(organizer, HttpMethod.Put, workflow.AvailabilityPath, workflow.ETag,
            new SubmitAvailabilityRequest([Window]));
        Assert.Equal(HttpStatusCode.OK, edited.StatusCode);
        using var stale = await Send(organizer, HttpMethod.Post, $"{workflow.Path}/publish", workflow.ETag, new PublishRequest(job.Id));
        Assert.Equal(HttpStatusCode.PreconditionFailed, stale.StatusCode);
        using var outdated = await Send(organizer, HttpMethod.Post, $"{workflow.Path}/publish", ETag(edited), new PublishRequest(job.Id));
        Assert.Equal(HttpStatusCode.Conflict, outdated.StatusCode);
        using var stillPublished = await volunteer.GetAsync(memberPath, token);
        Assert.Equal(publicSchedule.Id, (await Read<MemberPeriodResponse>(stillPublished)).Published?.Id);
    }

    [Fact]
    public async Task DraftWithMissingAssignmentsCannotBePublished()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host();
        using var organizer = host.Organizer();
        var workflow = await CreateWorkflowAsync(organizer);
        using var receipt = await Submit(organizer, workflow);
        var job = await WaitForJob(organizer, Location(receipt));
        Assert.Equal(JobState.Completed, job.State);

        var token = TestContext.Current.CancellationToken;
        await using var db = database.Open();
        await db.Assignments.Where(row => row.JobId == job.Id).ExecuteDeleteAsync(token);
        using var failed = await Send(organizer, HttpMethod.Post, $"{workflow.Path}/publish", workflow.ETag, new PublishRequest(job.Id));
        Assert.Equal(HttpStatusCode.Conflict, failed.StatusCode);
        Assert.Empty(await db.Publications.ToArrayAsync(token));
    }

    [Fact]
    public async Task LabeledDemoCanGenerateACompleteDraft()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host();
        using var organizer = host.Organizer();
        var token = TestContext.Current.CancellationToken;
        using var created = await organizer.PostAsync("/api/organizations/demo", null, token);
        var organization = await Read<OrganizationResponse>(created);
        Assert.True(organization.IsDemo);
        using var repeated = await organizer.PostAsync("/api/organizations/demo", null, token);
        Assert.Equal(organization.Id, (await Read<OrganizationResponse>(repeated)).Id);
        using var periods = await organizer.GetAsync($"/api/organizations/{organization.Id}/periods", token);
        var period = Assert.Single(await Read<PeriodResponse[]>(periods));
        using var queued = await Send(organizer, HttpMethod.Post, $"/api/organizations/{organization.Id}/periods/{period.Id}/jobs",
            $"\"{period.Revision}\"", new ScheduleJobRequest());
        var job = await WaitForJob(organizer, Location(queued));
        Assert.Equal(JobState.Completed, job.State);
        Assert.NotNull(job.DraftUrl);
        using var draftResponse = await organizer.GetAsync(job.DraftUrl, token);
        var draft = await Read<DraftResponse>(draftResponse);
        Assert.NotNull(draft.Quality);
        Assert.Equal(draft.Quality.RequiredPositions, draft.Quality.FilledPositions);
    }
}
