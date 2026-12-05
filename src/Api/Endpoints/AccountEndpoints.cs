using System.Security.Claims;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Identity;

namespace ShiftScheduler.Api.Endpoints;

public sealed record Credentials(string Username, string Password);
public sealed record AccountSession(string Username);

internal static class AccountEndpoints
{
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
        accounts.MapGet("/session", (ClaimsPrincipal user) => new AccountSession(user.Identity?.Name ?? user.FindFirstValue("sub")!))
            .RequireAuthorization("Account");
        accounts.MapPost("/logout", async (SignInManager<IdentityUser<Guid>> signIn) =>
        {
            await signIn.SignOutAsync();
            return Results.NoContent();
        }).RequireAuthorization("Account");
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
