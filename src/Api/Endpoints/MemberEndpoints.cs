using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using Microsoft.AspNetCore.WebUtilities;
using Microsoft.EntityFrameworkCore;
using ShiftScheduler.Api.Data;

namespace ShiftScheduler.Api.Endpoints;

public sealed record InvitationRequest(string Token);
public sealed record InvitationLink(Guid Id, DateTimeOffset ExpiresAt, string Path);
public sealed record InvitationStatus(Guid Id, DateTimeOffset ExpiresAt, DateTimeOffset? RedeemedAt, DateTimeOffset? RevokedAt);
public sealed record MemberAccessResponse(bool HasAccess, IReadOnlyList<InvitationStatus> Invitations);
public sealed record MemberOrganization(Guid Id, string Name, Guid MemberId, string MemberName, bool IsDemo = false);
public sealed record MemberPeriodResponse(PeriodDetails Period, AvailabilityResponse Availability, PublicationResponse? Published = null);

internal static class MemberEndpoints
{
    internal static void MapMemberEndpoints(this RouteGroupBuilder api)
    {
        var roster = api.MapGroup("/organizations/{organizationId:guid}/members/{memberId:guid}").WithTags("Member invitations");
        roster.MapGet("/access", GetAccess).Produces<MemberAccessResponse>().ProducesProblem(404);
        roster.MapPost("/invitations", IssueInvitation).Produces<InvitationLink>(201).ProducesProblem(404).ProducesProblem(409);
        roster.MapDelete("/invitations/{inviteId:guid}", RevokeInvitation).Produces(204).ProducesProblem(404).ProducesProblem(409);
        roster.MapDelete("/access", RevokeAccess).Produces(204).ProducesProblem(404);

        var member = api.MapGroup("/member").WithTags("Member workspace");
        member.MapPost("/invitations/redeem", RedeemInvitation).RequireRateLimiting("credentials")
            .Produces<MemberOrganization>().ProducesProblem(404).ProducesProblem(409);
        member.MapGet("/organizations", ReadOrganizations).Produces<MemberOrganization[]>();
        member.MapGet("/organizations/{organizationId:guid}/periods", ReadPeriods).Produces<PeriodResponse[]>().ProducesProblem(404);
        member.MapGet("/organizations/{organizationId:guid}/periods/{periodId:guid}", ReadPeriod)
            .Produces<MemberPeriodResponse>().ProducesProblem(404);
        member.MapPut("/organizations/{organizationId:guid}/periods/{periodId:guid}/availability", UpdateAvailability)
            .Produces<AvailabilityResponse>().ProducesProblem(404).ProducesProblem(412).ProducesProblem(428);
    }

    private static async Task<IResult> GetAccess(Guid organizationId, Guid memberId, ClaimsPrincipal user, SchedulingDbContext db,
        CancellationToken token)
    {
        if (!await OwnsMember(db, user, organizationId, memberId, token)) return Results.NotFound();

        var granted = await Grant(db, organizationId, memberId).AnyAsync(token);
        var invites = await Invitations(db, organizationId, memberId).OrderByDescending(row => row.ExpiresAt).Take(10).ToArrayAsync(token);
        return Results.Ok(new MemberAccessResponse(granted, invites.Select(i => new InvitationStatus(i.Id,
            DateTimeOffset.FromUnixTimeSeconds(i.ExpiresAt), ReadTime(i.RedeemedAt), ReadTime(i.RevokedAt))).ToArray()));
    }

    private static async Task<IResult> IssueInvitation(Guid organizationId, Guid memberId, ClaimsPrincipal user, SchedulingDbContext db,
        TimeProvider clock, CancellationToken token)
    {
        if (!await OwnsMember(db, user, organizationId, memberId, token)) return Results.NotFound();

        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await LockRosterMember(db, organizationId, memberId, token);
        if (await Grant(db, organizationId, memberId).AnyAsync(token))
        {
            return Results.Problem(statusCode: 409, title: "This member already has workspace access");
        }

        var now = clock.GetUtcNow();
        await RevokeUnusedAsync(db, organizationId, memberId, now.ToUnixTimeSeconds(), token);
        var secret = WebEncoders.Base64UrlEncode(RandomNumberGenerator.GetBytes(32));
        var invitation = new MemberInvitation
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            MemberId = memberId,
            TokenHash = Hash(secret),
            ExpiresAt = now.AddDays(3).ToUnixTimeSeconds()
        };
        db.Invitations.Add(invitation);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);

        return Results.Created((string?)null, new InvitationLink(invitation.Id,
            DateTimeOffset.FromUnixTimeSeconds(invitation.ExpiresAt), $"/invite#{secret}"));
    }

    private static async Task<IResult> RevokeInvitation(Guid organizationId, Guid memberId, Guid inviteId, ClaimsPrincipal user,
        SchedulingDbContext db, TimeProvider clock, CancellationToken token)
    {
        if (!await OwnsMember(db, user, organizationId, memberId, token)) return Results.NotFound();

        var record = Invitations(db, organizationId, memberId).Where(row => row.Id == inviteId);
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        if (await record.Where(row => row.RedeemedAt == null && row.RevokedAt == null)
            .ExecuteUpdateAsync(rows => rows.SetProperty(row => row.RevokedAt, now), token) == 1)
        {
            return Results.NoContent();
        }

        var invite = await record.FirstOrDefaultAsync(token);
        if (invite is null) return Results.NotFound();
        return invite.RedeemedAt is not null
            ? Results.Problem(statusCode: 409, title: "The invitation was accepted", detail: "Revoke workspace access to remove the member.")
            : Results.NoContent();
    }

    private static async Task<IResult> RevokeAccess(Guid organizationId, Guid memberId, ClaimsPrincipal user, SchedulingDbContext db,
        TimeProvider clock, CancellationToken token)
    {
        if (!await OwnsMember(db, user, organizationId, memberId, token)) return Results.NotFound();

        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await LockRosterMember(db, organizationId, memberId, token);
        await Grant(db, organizationId, memberId).ExecuteDeleteAsync(token);
        await RevokeUnusedAsync(db, organizationId, memberId, clock.GetUtcNow().ToUnixTimeSeconds(), token);
        await transaction.CommitAsync(token);
        return Results.NoContent();
    }

    private static async Task<IResult> RedeemInvitation(InvitationRequest request, ClaimsPrincipal user, SchedulingDbContext db,
        TimeProvider clock, CancellationToken token)
    {
        if (!OrganizerIdentity.TryGetAccountId(user, out var accountId)) return Results.Forbid();
        if (request.Token is not { Length: 43 } || !request.Token.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            return InvalidInvitation();
        }

        var hash = Hash(request.Token);
        var invite = await db.Invitations.AsNoTracking().SingleOrDefaultAsync(row => row.TokenHash == hash, token);
        var now = clock.GetUtcNow().ToUnixTimeSeconds();
        if (invite is null || invite.RevokedAt != null || invite.RedeemedAt != null || invite.ExpiresAt <= now)
        {
            return InvalidInvitation();
        }

        await using var transaction = await db.Database.BeginTransactionAsync(token);
        await LockRosterMember(db, invite.OrganizationId, invite.MemberId, token);
        if (await db.MemberAccess.AnyAsync(row => row.OrganizationId == invite.OrganizationId &&
            (row.MemberId == invite.MemberId || row.AccountId == accountId), token))
        {
            return Results.Problem(statusCode: 409, title: "Workspace access is already assigned");
        }

        now = clock.GetUtcNow().ToUnixTimeSeconds();
        if (await db.Invitations.Where(row => row.Id == invite.Id && row.RedeemedAt == null && row.RevokedAt == null && row.ExpiresAt > now)
            .ExecuteUpdateAsync(rows => rows.SetProperty(row => row.RedeemedAt, now), token) != 1)
        {
            return InvalidInvitation();
        }

        db.MemberAccess.Add(new MemberAccessGrant
        {
            OrganizationId = invite.OrganizationId,
            MemberId = invite.MemberId,
            AccountId = accountId,
            GrantedAt = now
        });
        try
        {
            await db.SaveChangesAsync(token);
        }
        catch (DbUpdateException exception) when (JobEndpoints.IsUniqueViolation(exception))
        {
            return Results.Problem(statusCode: 409, title: "Workspace access is already assigned");
        }

        var organization = await OrganizationsFor(db, accountId, invite.OrganizationId).SingleAsync(token);
        await transaction.CommitAsync(token);
        return Results.Ok(organization);
    }

    private static async Task<IResult> ReadOrganizations(ClaimsPrincipal user, SchedulingDbContext db, CancellationToken token)
    {
        if (!OrganizerIdentity.TryGetAccountId(user, out var accountId)) return Results.Ok(Array.Empty<MemberOrganization>());
        return Results.Ok(await OrganizationsFor(db, accountId).ToArrayAsync(token));
    }

    private static async Task<IResult> ReadPeriods(Guid organizationId, ClaimsPrincipal user, SchedulingDbContext db, CancellationToken token)
    {
        if (await FindAccessAsync(db, user, organizationId, token) is null) return Results.NotFound();

        return Results.Ok(await db.Periods.Where(row => row.OrganizationId == organizationId)
            .OrderBy(row => row.Name).ThenBy(row => row.Id).Take(100)
            .Select(row => new PeriodResponse(row.Id, row.Name, row.Revision)).ToArrayAsync(token));
    }

    private static async Task<IResult> ReadPeriod(Guid organizationId, Guid periodId, ClaimsPrincipal user, HttpResponse response,
        SchedulingDbContext db, CancellationToken token)
    {
        var access = await FindAccessAsync(db, user, organizationId, token);
        if (access is null) return Results.NotFound();

        var period = await db.Periods.AsNoTracking().SingleOrDefaultAsync(row => row.Id == periodId && row.OrganizationId == organizationId, token);
        if (period is null) return Results.NotFound();

        var details = await PeriodEndpoints.LoadPeriodDetailsAsync(db, period, token);
        var availability = await PeriodEndpoints.LoadAvailabilityAsync(db, period, access.MemberId, token);
        if (!await db.AtRevision(organizationId, periodId, period.Revision).AnyAsync(token))
        {
            return Results.Problem(statusCode: 409, title: "Scheduling inputs changed during this read", detail: "Fetch availability again.");
        }

        ApiInput.SetRevision(response, period.Revision);
        var published = await PublicationEndpoints.ReadLatestAsync(db, organizationId, periodId, access.MemberId, token);
        return Results.Ok(new MemberPeriodResponse(details, availability, published));
    }

    private static async Task<IResult> UpdateAvailability(Guid organizationId, Guid periodId, SubmitAvailabilityRequest request,
        ClaimsPrincipal user, HttpContext http, SchedulingDbContext db, CancellationToken token)
    {
        var access = await FindAccessAsync(db, user, organizationId, token);
        if (access is null || !await db.Periods.AnyAsync(row => row.Id == periodId && row.OrganizationId == organizationId, token))
        {
            return Results.NotFound();
        }

        return await PeriodEndpoints.SaveAvailabilityAsync(organizationId, periodId, access.MemberId, request, http, db, access.AccountId, token);
    }

    internal static Task<MemberAccessGrant?> FindAccessAsync(SchedulingDbContext db, ClaimsPrincipal user, Guid org, CancellationToken token) =>
        OrganizerIdentity.TryGetAccountId(user, out var accountId)
            ? db.MemberAccess.AsNoTracking().SingleOrDefaultAsync(row => row.OrganizationId == org && row.AccountId == accountId, token)
            : Task.FromResult<MemberAccessGrant?>(null);

    private static IQueryable<MemberOrganization> OrganizationsFor(SchedulingDbContext db, Guid accountId, Guid? organizationId = null) =>
        from grant in db.MemberAccess
        where grant.AccountId == accountId && (organizationId == null || grant.OrganizationId == organizationId)
        join org in db.Organizations on grant.OrganizationId equals org.Id
        join member in db.Members on new { grant.OrganizationId, Id = grant.MemberId } equals new { member.OrganizationId, member.Id }
        orderby org.Name, org.Id
        select new MemberOrganization(org.Id, org.Name, member.Id, member.Name, org.IsDemo);

    private static async Task<bool> OwnsMember(SchedulingDbContext db, ClaimsPrincipal user, Guid org, Guid member, CancellationToken token) =>
        await db.OwnsOrganization(user, org, token) &&
        await db.Members.AnyAsync(row => row.OrganizationId == org && row.Id == member, token);

    private static Task<int> LockRosterMember(SchedulingDbContext db, Guid org, Guid member, CancellationToken token) =>
        db.Members.Where(row => row.OrganizationId == org && row.Id == member)
            .ExecuteUpdateAsync(rows => rows.SetProperty(row => row.Name, row => row.Name), token);

    private static Task<int> RevokeUnusedAsync(SchedulingDbContext db, Guid org, Guid member, long now, CancellationToken token) =>
        Invitations(db, org, member).Where(row => row.RedeemedAt == null && row.RevokedAt == null && row.ExpiresAt > now)
            .ExecuteUpdateAsync(rows => rows.SetProperty(row => row.RevokedAt, now), token);

    private static IQueryable<MemberAccessGrant> Grant(SchedulingDbContext db, Guid org, Guid member) =>
        db.MemberAccess.Where(row => row.OrganizationId == org && row.MemberId == member);

    private static IQueryable<MemberInvitation> Invitations(SchedulingDbContext db, Guid org, Guid member) =>
        db.Invitations.Where(row => row.OrganizationId == org && row.MemberId == member);

    private static DateTimeOffset? ReadTime(long? seconds) => seconds is long value ? DateTimeOffset.FromUnixTimeSeconds(value) : null;

    private static string Hash(string secret) => Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(secret)));

    private static IResult InvalidInvitation() => Results.Problem(statusCode: 404,
        title: "Invitation unavailable", detail: "The link is invalid, expired, revoked or already used. Ask your organizer for a new link.");
}
