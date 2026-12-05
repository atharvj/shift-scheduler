using System.Net;
using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace ShiftScheduler.Api.Endpoints;

public sealed record Credentials(string Username, string Password);
public sealed record AccountSession(string Username, bool IsGuest = false);

internal static class AccountEndpoints
{
    private const string GuestPrefix = "demo:";

    internal static bool IsGuest(ClaimsPrincipal user) =>
        OrganizerIdentity.IsCookie(user) && user.Identity?.Name?.StartsWith(GuestPrefix, StringComparison.Ordinal) == true;

    internal static void MapAccountEndpoints(this WebApplication app)
    {
        var accounts = app.MapGroup("/api/auth").WithTags("Accounts");
        accounts.MapGet("/csrf", (HttpContext context, IAntiforgery antiforgery) =>
        {
            var token = antiforgery.GetAndStoreTokens(context).RequestToken!;
            context.Response.Cookies.Append("XSRF-TOKEN", token, new CookieOptions
            {
                Secure = context.Request.IsHttps || !app.Environment.IsDevelopment(),
                HttpOnly = false,
                SameSite = SameSiteMode.Strict,
                Path = "/",
                IsEssential = true
            });
            return Results.Ok(new { token });
        });
        accounts.MapPost("/register", Register).WithMetadata(new RequiresBrowserToken()).RequireRateLimiting("credentials").Produces<AccountSession>(201).ProducesValidationProblem();
        accounts.MapPost("/login", Login).WithMetadata(new RequiresBrowserToken()).RequireRateLimiting("credentials").Produces<AccountSession>().ProducesProblem(401);
        if (app.Environment.IsDevelopment() && app.Configuration.GetValue<bool>("Demo:EnableGuest"))
        {
            accounts.MapGet("/demo", (HttpContext context) => IsLocal(context) ? Results.NoContent() : Results.NotFound());
            accounts.MapPost("/demo", OpenGuestSession).WithMetadata(new RequiresBrowserToken()).RequireRateLimiting("credentials");
        }
        accounts.MapGet("/session", (ClaimsPrincipal user) => Session(user))
            .RequireAuthorization("Account");
        accounts.MapPost("/logout", async (SignInManager<IdentityUser<Guid>> signIn) =>
        {
            await signIn.SignOutAsync();
            return Results.NoContent();
        }).RequireAuthorization("Account");
    }

    private static AccountSession Session(ClaimsPrincipal user) => IsGuest(user)
        ? new("Demo guest", true)
        : new(user.Identity?.Name ?? user.FindFirstValue("sub")!);

    private static bool IsLocal(HttpContext context) =>
        context.Connection.RemoteIpAddress is { } address && IPAddress.IsLoopback(address) &&
        (context.Request.Host.Host == "localhost" ||
         IPAddress.TryParse(context.Request.Host.Host, out var host) && IPAddress.IsLoopback(host));

    private static async Task<IResult> OpenGuestSession(HttpContext context, UserManager<IdentityUser<Guid>> users,
        SignInManager<IdentityUser<Guid>> signIn)
    {
        if (!IsLocal(context)) return Results.NotFound();
        if (context.User.Identity?.IsAuthenticated == true) return Results.Ok(Session(context.User));

        var id = Guid.NewGuid();
        // The colon is outside the public registration and login alphabet.
        var account = new IdentityUser<Guid> { Id = id, UserName = GuestPrefix + id.ToString("N") };
        if (!(await users.CreateAsync(account)).Succeeded) return Results.Problem();
        await signIn.SignInAsync(account, isPersistent: false);
        return Results.Ok(new AccountSession("Demo guest", true));
    }

    private static async Task<IResult> Register(Credentials request, UserManager<IdentityUser<Guid>> users,
        SignInManager<IdentityUser<Guid>> signIn)
    {
        if (!ValidUsername(request.Username) || request.Password is not { Length: >= 12 and <= 128 })
        {
            return ApiInput.Invalid("credentials", "Use a 3–32 character username and a password of 12–128 characters.");
        }

        var account = new IdentityUser<Guid> { Id = Guid.NewGuid(), UserName = request.Username, LockoutEnabled = true };
        var result = await users.CreateAsync(account, request.Password);
        if (!result.Succeeded)
        {
            return ApiInput.Invalid("credentials", "The username or password could not be registered. Try a different username.");
        }

        await signIn.SignInAsync(account, isPersistent: false);
        return Results.Created("/api/auth/session", new AccountSession(request.Username));
    }

    private static async Task<IResult> Login(Credentials request, SignInManager<IdentityUser<Guid>> signIn)
    {
        if (!ValidUsername(request.Username) || request.Password is not { Length: > 0 and <= 128 })
        {
            return Denied();
        }

        var result = await signIn.PasswordSignInAsync(request.Username, request.Password, isPersistent: false, lockoutOnFailure: true);
        return result.Succeeded ? Results.Ok(new AccountSession(request.Username)) : Denied();
    }

    private static bool ValidUsername(string? username) => username is { Length: >= 3 and <= 32 } &&
        username.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_' or '.');

    private static IResult Denied() => Results.Problem(statusCode: 401, title: "Sign-in unsuccessful",
        detail: "Check your username and password. After repeated attempts, wait a few minutes and try again.");
}
