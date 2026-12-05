using System.Security.Claims;
using Microsoft.EntityFrameworkCore;
using ShiftScheduler.Api.Data;

namespace ShiftScheduler.Api.Endpoints;

internal static class OrganizationEndpoints
{
    internal static void MapOrganizationEndpoints(this RouteGroupBuilder api)
    {
        var organizations = api.MapGroup("/organizations").WithTags("Organizations");
        organizations.MapPost("", CreateOrganization).Produces<OrganizationResponse>(201).ProducesValidationProblem();
        organizations.MapPost("/demo", DemoWorkspace.CreateAsync).Produces<OrganizationResponse>(201);
        organizations.MapGet("", ListOrganizations).Produces<OrganizationResponse[]>();
        organizations.MapGet("/{organizationId:guid}", ReadOrganization).Produces<OrganizationResponse>().ProducesProblem(404);
        organizations.MapPost("/{organizationId:guid}/members", RegisterMember)
            .Produces<MemberResponse>(201).ProducesValidationProblem().ProducesProblem(404);
        organizations.MapGet("/{organizationId:guid}/members", ListMembers).Produces<MemberResponse[]>().ProducesProblem(404);
        organizations.MapGet("/{organizationId:guid}/members/{memberId:guid}", ReadMember)
            .Produces<MemberResponse>().ProducesProblem(404);
    }

    internal static IQueryable<Organization> OwnedOrganizations(this SchedulingDbContext db, ClaimsPrincipal user)
    {
        var owner = OrganizerIdentity.OwnerKey(user);
        return db.Organizations.Where(organization => organization.OwnerKey == owner);
    }

    internal static Task<bool> OwnsOrganization(this SchedulingDbContext db, ClaimsPrincipal user, Guid id, CancellationToken token) =>
        db.OwnedOrganizations(user).AnyAsync(organization => organization.Id == id, token);

    private static async Task<IResult> CreateOrganization(NameRequest request, ClaimsPrincipal user, SchedulingDbContext db, CancellationToken token)
    {
        if (AccountEndpoints.IsGuest(user))
        {
            return Results.Problem(statusCode: 403, detail: "Sign in with your own account to create an organization.");
        }
        if (!ApiInput.ValidName(request.Name))
        {
            return ApiInput.Invalid("name", "Use a name of 1 to 120 characters.");
        }

        var organization = new Organization { Id = Guid.NewGuid(), OwnerKey = OrganizerIdentity.OwnerKey(user), Name = request.Name.Trim() };
        db.Organizations.Add(organization);
        await db.SaveChangesAsync(token);
        return Results.Created($"/api/organizations/{organization.Id}", new OrganizationResponse(organization.Id, organization.Name));
    }

    private static async Task<IResult> ListOrganizations(ClaimsPrincipal user, SchedulingDbContext db, CancellationToken token,
        int offset = 0, int limit = 50)
    {
        if (offset < 0 || limit is < 1 or > 100)
        {
            return ApiInput.Invalid("pagination", "Use an offset of at least zero and a limit of 1 to 100.");
        }

        return Results.Ok(await db.OwnedOrganizations(user).OrderBy(row => row.Id).Skip(offset).Take(limit)
            .Select(row => new OrganizationResponse(row.Id, row.Name, row.IsDemo)).ToArrayAsync(token));
    }

    private static async Task<IResult> ReadOrganization(Guid organizationId, ClaimsPrincipal user, SchedulingDbContext db, CancellationToken token)
    {
        var organization = await db.OwnedOrganizations(user).Where(row => row.Id == organizationId)
            .Select(row => new OrganizationResponse(row.Id, row.Name, row.IsDemo)).SingleOrDefaultAsync(token);
        return organization is null ? Results.NotFound() : Results.Ok(organization);
    }

    private static async Task<IResult> RegisterMember(Guid organizationId, RegisterMemberRequest request, ClaimsPrincipal user,
        SchedulingDbContext db, CancellationToken token)
    {
        if (!await db.OwnsOrganization(user, organizationId, token))
        {
            return Results.NotFound();
        }

        if (!ApiInput.ValidName(request.Name) || request.Roles is null || request.Roles.Count > 24 ||
            request.Roles.Any(role => !ApiInput.ValidRole(role)) || request.Roles.Distinct(StringComparer.Ordinal).Count() != request.Roles.Count)
        {
            return ApiInput.Invalid("member", "Use a name of 1 to 120 characters and up to 24 distinct lowercase role identifiers.");
        }

        var member = new RosterMember { Id = Guid.NewGuid(), OrganizationId = organizationId, Name = request.Name.Trim() };
        db.Members.Add(member);
        db.MemberRoles.AddRange(request.Roles.Select(role => new MemberRole { OrganizationId = organizationId, MemberId = member.Id, Role = role }));
        await db.SaveChangesAsync(token);
        return Results.Created($"/api/organizations/{organizationId}/members/{member.Id}",
            new MemberResponse(member.Id, member.Name, request.Roles));
    }

    private static async Task<IResult> ListMembers(Guid organizationId, ClaimsPrincipal user, SchedulingDbContext db, CancellationToken token,
        int offset = 0, int limit = 50)
    {
        if (!await db.OwnsOrganization(user, organizationId, token))
        {
            return Results.NotFound();
        }

        if (offset < 0 || limit is < 1 or > 100)
        {
            return ApiInput.Invalid("pagination", "Use an offset of at least zero and a limit of 1 to 100.");
        }

        var members = await db.Members.Where(row => row.OrganizationId == organizationId)
            .OrderBy(row => row.Id).Skip(offset).Take(limit).ToArrayAsync(token);
        var ids = members.Select(row => row.Id).ToArray();
        var roles = await db.MemberRoles.Where(row => row.OrganizationId == organizationId && ids.Contains(row.MemberId))
            .OrderBy(row => row.Role).ToArrayAsync(token);
        var byMember = roles.ToLookup(row => row.MemberId, row => row.Role);
        return Results.Ok(members.Select(row => new MemberResponse(row.Id, row.Name, byMember[row.Id].ToArray())).ToArray());
    }

    private static async Task<IResult> ReadMember(Guid organizationId, Guid memberId, ClaimsPrincipal user,
        SchedulingDbContext db, CancellationToken token)
    {
        if (!await db.OwnsOrganization(user, organizationId, token))
        {
            return Results.NotFound();
        }

        var member = await db.Members.SingleOrDefaultAsync(row => row.OrganizationId == organizationId && row.Id == memberId, token);
        if (member is null)
        {
            return Results.NotFound();
        }

        var roles = await db.MemberRoles.Where(row => row.OrganizationId == organizationId && row.MemberId == memberId)
            .OrderBy(row => row.Role).Select(row => row.Role).ToArrayAsync(token);
        return Results.Ok(new MemberResponse(member.Id, member.Name, roles));
    }
}
