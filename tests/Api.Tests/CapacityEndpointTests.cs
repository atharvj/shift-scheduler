using System.Net;
using Microsoft.EntityFrameworkCore;
using ShiftScheduler.Optimization.Capacity;
using static ShiftScheduler.Api.Tests.TestRequests;

namespace ShiftScheduler.Api.Tests;

public sealed class CapacityEndpointTests
{
    [Fact]
    public async Task CapacityIsOrganizerOnlyAndLeavesSchedulingDataUntouched()
    {
        await using var database = new TestDatabase();
        await using var host = database.Host(worker: false);
        using var owner = host.Organizer();
        using var outsider = host.Organizer("capacity-outsider");
        using var guest = host.CreateClient();
        var workflow = await CreateWorkflowAsync(owner);
        var token = TestContext.Current.CancellationToken;
        var path = $"/api/organizations/{workflow.OrganizationId}/capacity";

        using var defaults = await owner.GetAsync(path, token);
        var study = await Read<CapacityStudy>(defaults);
        var one = study with { Trials = 1, Scenarios = [study.Scenarios[0]] };
        using var anonymous = await guest.GetAsync(path, token);
        Assert.Equal(HttpStatusCode.Unauthorized, anonymous.StatusCode);
        using var denied = await Send(outsider, HttpMethod.Post, path, null, one);
        Assert.Equal(HttpStatusCode.NotFound, denied.StatusCode);
        using var invalid = await Send(owner, HttpMethod.Post, path, null, study with { Trials = 25 });
        Assert.Equal(HttpStatusCode.BadRequest, invalid.StatusCode);

        using var response = await Send(owner, HttpMethod.Post, path, null, one);
        var report = await Read<CapacityReport>(response);
        Assert.Equal(3, report.Rows.Count);
        Assert.All(report.Rows, row =>
        {
            Assert.Equal(row.DemandPositions, row.FilledPositions + row.UnmetPositions);
            Assert.InRange(row.RecoveredAssignments, 0, row.LostAssignments);
        });
        using var unchanged = await owner.GetAsync(workflow.Path, token);
        Assert.Equal(workflow.ETag, ETag(unchanged));
        await using var db = database.Open();
        Assert.False(await db.Jobs.AnyAsync(token));
    }
}
