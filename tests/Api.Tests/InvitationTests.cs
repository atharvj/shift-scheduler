using System.Net;
using Microsoft.EntityFrameworkCore;
using ShiftScheduler.Api.Endpoints;
using static ShiftScheduler.Api.Tests.TestRequests;

namespace ShiftScheduler.Api.Tests;

public sealed class InvitationTests
{
    [Fact]
    public async Task InvitationIsSingleUseAndGrantsOnlyTheMembersOwnWorkspaceAndAvailability()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host(worker: false);
        using var owner = host.Organizer();
        using var outsider = host.Organizer("separate-owner");
        using var volunteer = host.CreateClient();
        var workflow = await CreateWorkflowAsync(owner);
        var foreign = await CreateWorkflowAsync(outsider);
        var invitePath = $"/api/organizations/{workflow.OrganizationId}/members/{workflow.MemberId}";
        var memberPath = $"/api/member/organizations/{workflow.OrganizationId}/periods/{workflow.PeriodId}";
        var token = TestContext.Current.CancellationToken;

        using var someoneElsesInvite = await outsider.PostAsync($"{invitePath}/invitations", null, token);
        Assert.Equal(HttpStatusCode.NotFound, someoneElsesInvite.StatusCode);
        using var invitation = await owner.PostAsync($"{invitePath}/invitations", null, token);
        var link = await Read<InvitationLink>(invitation);
        var secret = link.Path.Split('#')[1];
        await using (var db = database.Open())
        {
            var stored = await db.Invitations.SingleAsync(token);
            Assert.NotEqual(secret, stored.TokenHash);
            Assert.Equal(64, stored.TokenHash.Length);
        }

        await AccountTests.RegisterAsync(volunteer, new("volunteer-one", "synthetic-test-password"));
        using var before = await volunteer.GetAsync(memberPath, token);
        Assert.Equal(HttpStatusCode.NotFound, before.StatusCode);
        using var accepted = await AccountTests.PostVerifiedAsync(volunteer, "/api/member/invitations/redeem", new InvitationRequest(secret));
        Assert.Equal(workflow.MemberId, (await Read<MemberOrganization>(accepted)).MemberId);
        using var memberOrganizations = await volunteer.GetAsync("/api/member/organizations", token);
        Assert.Equal(workflow.OrganizationId, Assert.Single(await Read<MemberOrganization[]>(memberOrganizations)).Id);
        using var replay = await AccountTests.PostVerifiedAsync(volunteer, "/api/member/invitations/redeem", new InvitationRequest(secret));
        Assert.Equal(HttpStatusCode.NotFound, replay.StatusCode);

        using var memberPeriod = await volunteer.GetAsync(memberPath, token);
        var view = await Read<MemberPeriodResponse>(memberPeriod);
        Assert.Equal(workflow.MemberId, view.Availability.MemberId);
        Assert.True(view.Availability.Submitted);
        Assert.Null(view.Period.RespondedMemberIds);
        using var changed = await AccountTests.SendVerifiedAsync(volunteer, HttpMethod.Put, $"{memberPath}/availability",
            new SubmitAvailabilityRequest([Window], [new(workflow.ShiftId, 2)]), ETag(memberPeriod));
        Assert.Equal(HttpStatusCode.OK, changed.StatusCode);
        using var empty = await AccountTests.SendVerifiedAsync(volunteer, HttpMethod.Put, $"{memberPath}/availability",
            new SubmitAvailabilityRequest([]), ETag(changed));
        Assert.True((await Read<AvailabilityResponse>(empty)).Submitted);
        using var refreshed = await volunteer.GetAsync(memberPath, token);
        Assert.True((await Read<MemberPeriodResponse>(refreshed)).Availability.Submitted);
        using var organizerView = await owner.GetAsync(workflow.Path, token);
        Assert.Equal(workflow.MemberId, Assert.Single((await Read<PeriodDetails>(organizerView)).RespondedMemberIds!));
        using var organizerOnly = await volunteer.GetAsync(workflow.Path, token);
        Assert.Equal(HttpStatusCode.NotFound, organizerOnly.StatusCode);
        using var wrongPeriod = await volunteer.GetAsync($"/api/member/organizations/{workflow.OrganizationId}/periods/{foreign.PeriodId}", token);
        Assert.Equal(HttpStatusCode.NotFound, wrongPeriod.StatusCode);

        using var revoke = await owner.DeleteAsync($"{invitePath}/access", token);
        Assert.Equal(HttpStatusCode.NoContent, revoke.StatusCode);
        using var after = await volunteer.GetAsync(memberPath, token);
        Assert.Equal(HttpStatusCode.NotFound, after.StatusCode);
    }

    [Fact]
    public async Task RevokedAndExpiredInvitationsCannotBeRedeemed()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host(worker: false);
        using var owner = host.Organizer();
        using var volunteer = host.CreateClient();
        var workflow = await CreateWorkflowAsync(owner);
        var path = $"/api/organizations/{workflow.OrganizationId}/members/{workflow.MemberId}/invitations";
        var token = TestContext.Current.CancellationToken;
        await AccountTests.RegisterAsync(volunteer, new("volunteer-two", "synthetic-test-password"));

        using var firstResponse = await owner.PostAsync(path, null, token);
        var first = await Read<InvitationLink>(firstResponse);
        using var revoked = await owner.DeleteAsync($"{path}/{first.Id}", token);
        Assert.Equal(HttpStatusCode.NoContent, revoked.StatusCode);
        using var rejected = await AccountTests.PostVerifiedAsync(volunteer, "/api/member/invitations/redeem", new InvitationRequest(first.Path.Split('#')[1]));
        Assert.Equal(HttpStatusCode.NotFound, rejected.StatusCode);

        using var secondResponse = await owner.PostAsync(path, null, token);
        var second = await Read<InvitationLink>(secondResponse);
        await using (var db = database.Open())
        {
            await db.Invitations.Where(row => row.Id == second.Id).ExecuteUpdateAsync(rows => rows.SetProperty(row => row.ExpiresAt, 1L), token);
        }
        using var expired = await AccountTests.PostVerifiedAsync(volunteer, "/api/member/invitations/redeem", new InvitationRequest(second.Path.Split('#')[1]));
        Assert.Equal(HttpStatusCode.NotFound, expired.StatusCode);
    }
}
