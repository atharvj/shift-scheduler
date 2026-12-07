using System.Security.Claims;
using ShiftScheduler.Api.Data;
using ShiftScheduler.Optimization.Capacity;

namespace ShiftScheduler.Api.Endpoints;

internal static class CapacityEndpoints
{
    internal static void MapCapacityEndpoints(this RouteGroupBuilder api)
    {
        var capacity = api.MapGroup("/organizations/{organizationId:guid}/capacity").WithTags("Capacity planning");
        capacity.MapGet("", Read).Produces<CapacityStudy>().ProducesProblem(404);
        capacity.MapPost("", Run).RequireRateLimiting("capacity")
            .Produces<CapacityReport>().ProducesValidationProblem().ProducesProblem(404).ProducesProblem(429).ProducesProblem(503);
    }

    private static async Task<IResult> Read(Guid organizationId, ClaimsPrincipal user, SchedulingDbContext db, CancellationToken token) =>
        await db.OwnsOrganization(user, organizationId, token) ? Results.Ok(CapacityStudy.Example()) : Results.NotFound();

    private static async Task<IResult> Run(Guid organizationId, CapacityStudy study, ClaimsPrincipal user,
        SchedulingDbContext db, CancellationToken token)
    {
        if (!await db.OwnsOrganization(user, organizationId, token)) return Results.NotFound();
        if (study.Validate(maxTrials: 24, maxScenarios: 6) is { } error) return ApiInput.Invalid("study", error);
        if (study.Trials * study.Scenarios.Count > 96) return ApiInput.Invalid("study", "Use up to 96 simulated weeks in one run.");

        using var deadline = CancellationTokenSource.CreateLinkedTokenSource(token);
        deadline.CancelAfter(TimeSpan.FromSeconds(45));
        try
        {
            var report = await Task.Run(() => CapacitySimulator.Run(study, deadline.Token), deadline.Token);
            return Results.Ok(report);
        }
        catch (OperationCanceledException) when (!token.IsCancellationRequested)
        {
            return Results.Problem(statusCode: 503, detail: "The study took too long. Try fewer trials or scenarios.");
        }
    }
}
