using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using ShiftScheduler.Api.Data;
using ShiftScheduler.Api.Jobs;

namespace ShiftScheduler.Api.Endpoints;

public sealed record PublishRequest(Guid JobId);
public sealed record PublicationResponse(Guid Id, Guid JobId, Guid InputRevision, DateTimeOffset PublishedAt,
    IReadOnlyList<DraftAssignmentResponse> Assignments, IReadOnlyList<ShiftResponse> Shifts);

internal static class PublicationEndpoints
{
    internal static void MapPublicationEndpoints(this RouteGroupBuilder api)
    {
        var period = api.MapGroup(PeriodEndpoints.PeriodRoute + "/{periodId:guid}").WithTags("Published schedules");
        period.MapPost("/publish", Publish).WithDescription("Requires the current period ETag in the If-Match header.")
            .Produces<PublicationResponse>(201).Produces<PublicationResponse>()
            .ProducesProblem(404).ProducesProblem(409).ProducesProblem(412).ProducesProblem(428);
        period.MapGet("/published", ReadPublished).Produces<PublicationResponse>().ProducesProblem(404);
    }

    private static async Task<IResult> Publish(Guid organizationId, Guid periodId, PublishRequest request, ClaimsPrincipal user,
        HttpRequest http, SchedulingDbContext db, TimeProvider clock, CancellationToken token)
    {
        if (await db.OwnedPeriod(user, organizationId, periodId, token) is null) return Results.NotFound();
        if (ApiInput.ReadRevision(http, out var revision) is { } error) return error;

        await using var transaction = await db.Database.BeginTransactionAsync(token);
        if (await db.AtRevision(organizationId, periodId, revision)
            .ExecuteUpdateAsync(rows => rows.SetProperty(row => row.Revision, row => row.Revision), token) != 1)
        {
            return ApiInput.StaleRevision();
        }

        var draft = await JobEndpoints.FindDraftAsync(db, organizationId, periodId, null, token);
        if (draft is null || draft.JobId != request.JobId)
        {
            return Results.Problem(statusCode: 409, title: "The draft is no longer current",
                detail: "Generate or review the current draft before publishing.");
        }

        var assignments = await JobEndpoints.ReadAssignmentsAsync(db, draft, null, token);
        var snapshot = await ProblemSnapshot.ReadStoredAsync(db, draft, token);
        if (!JobEndpoints.ValidateDraft(snapshot, assignments).IsValid)
        {
            return Results.Problem(statusCode: 409, title: "The draft failed validation",
                detail: "Generate a new draft and review its coverage before publishing.");
        }

        var shifts = await ProblemSnapshot.DescribeShiftsAsync(db, draft, snapshot, token);
        var published = await db.Publications.SingleOrDefaultAsync(row => row.OrganizationId == organizationId &&
            row.PeriodId == periodId && row.JobId == draft.JobId, token);
        if (published is not null)
        {
            await transaction.CommitAsync(token);
            return Results.Ok(Response(published, draft, assignments, shifts));
        }

        var lastPublication = await db.Publications.Where(row => row.OrganizationId == organizationId && row.PeriodId == periodId)
            .MaxAsync(row => (long?)row.PublishedAt, token);
        published = new PublishedSchedule
        {
            Id = Guid.NewGuid(),
            OrganizationId = organizationId,
            PeriodId = periodId,
            JobId = draft.JobId,
            PublishedAt = Math.Max(clock.GetUtcNow().ToUnixTimeMilliseconds(), (lastPublication ?? -1) + 1)
        };
        db.Publications.Add(published);
        await db.SaveChangesAsync(token);
        await transaction.CommitAsync(token);
        return Results.Created($"{PeriodEndpoints.PeriodUrl(organizationId, periodId)}/published", Response(published, draft, assignments, shifts));
    }

    private static async Task<IResult> ReadPublished(Guid organizationId, Guid periodId, ClaimsPrincipal user,
        SchedulingDbContext db, CancellationToken token)
    {
        if (await db.OwnedPeriod(user, organizationId, periodId, token) is null) return Results.NotFound();

        var published = await ReadLatestAsync(db, organizationId, periodId, null, token);
        return published is null ? Results.NotFound() : Results.Ok(published);
    }

    internal static async Task<PublicationResponse?> ReadLatestAsync(SchedulingDbContext db, Guid org, Guid period,
        Guid? memberId, CancellationToken token)
    {
        var latest = await db.Publications.Where(row => row.OrganizationId == org && row.PeriodId == period)
            .OrderByDescending(row => row.PublishedAt).ThenByDescending(row => row.Id).FirstOrDefaultAsync(token);
        if (latest is null) return null;

        var draft = await db.Drafts.SingleAsync(row => row.OrganizationId == org && row.PeriodId == period && row.JobId == latest.JobId, token);
        var assignments = await JobEndpoints.ReadAssignmentsAsync(db, draft, memberId, token);
        var snapshot = await ProblemSnapshot.ReadStoredAsync(db, draft, token);
        var shifts = await ProblemSnapshot.DescribeShiftsAsync(db, draft, snapshot, token);
        if (memberId.HasValue)
        {
            var assigned = assignments.Select(row => row.ShiftId).ToHashSet();
            shifts = shifts.Where(shift => assigned.Contains(shift.Id)).ToArray();
        }
        return Response(latest, draft, assignments, shifts);
    }

    private static PublicationResponse Response(PublishedSchedule publication, ScheduleDraft draft,
        IReadOnlyList<DraftAssignmentResponse> assignments, IReadOnlyList<ShiftResponse> shifts) =>
        new(publication.Id, publication.JobId, draft.InputRevision, DateTimeOffset.FromUnixTimeMilliseconds(publication.PublishedAt), assignments, shifts);
}
