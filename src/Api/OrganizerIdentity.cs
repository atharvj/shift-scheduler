using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using System.Threading.RateLimiting;
using Microsoft.AspNetCore.Antiforgery;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.AspNetCore.Identity;
using Microsoft.AspNetCore.RateLimiting;
using Microsoft.Extensions.Options;
using ShiftScheduler.Api.Data;

namespace ShiftScheduler.Api;

internal static class OrganizerIdentity
{
    private const string PolicyScheme = "SchedulerAuthentication";
    private const string DevelopmentScheme = "DevelopmentOrganizer";
    internal const string DevelopmentHeader = "X-Development-Organizer";

    internal static void Configure(WebApplicationBuilder builder)
    {
        var development = builder.Environment.IsDevelopment();
        builder.Services.AddIdentityCore<IdentityUser<Guid>>(options =>
        {
            options.User.AllowedUserNameCharacters += ":";
            options.Password.RequiredLength = 12;
            options.Password.RequireNonAlphanumeric = false;
            options.Password.RequireDigit = false;
            options.Password.RequireUppercase = false;
            options.Password.RequireLowercase = false;
            options.Lockout.MaxFailedAccessAttempts = 5;
            options.Lockout.DefaultLockoutTimeSpan = TimeSpan.FromMinutes(15);
        }).AddEntityFrameworkStores<SchedulingDbContext>().AddSignInManager();
        builder.Services.Configure<SecurityStampValidatorOptions>(options => options.ValidationInterval = TimeSpan.FromMinutes(5));

        var authentication = builder.Services.AddAuthentication(PolicyScheme)
            .AddPolicyScheme(PolicyScheme, null, options => options.ForwardDefaultSelector = SelectScheme)
            .AddCookie(IdentityConstants.ApplicationScheme, options =>
            {
                options.Cookie.Name = development ? "ShiftScheduler.Session" : "__Host-ShiftScheduler.Session";
                options.Cookie.Path = "/";
                options.Cookie.HttpOnly = true;
                options.Cookie.SameSite = SameSiteMode.Lax;
                options.Cookie.SecurePolicy = development ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
                options.ExpireTimeSpan = TimeSpan.FromHours(12);
                options.SlidingExpiration = false;
                options.Events.OnValidatePrincipal = SecurityStampValidator.ValidatePrincipalAsync;
                options.Events.OnRedirectToLogin = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status401Unauthorized;
                    return Task.CompletedTask;
                };
                options.Events.OnRedirectToAccessDenied = context =>
                {
                    context.Response.StatusCode = StatusCodes.Status403Forbidden;
                    return Task.CompletedTask;
                };
            })
            .AddJwtBearer();

        if (development)
        {
            authentication.AddScheme<AuthenticationSchemeOptions, DevelopmentOrganizerHandler>(DevelopmentScheme, _ => { });
        }

        builder.Services.AddOptions<JwtBearerOptions>(JwtBearerDefaults.AuthenticationScheme)
            .Configure<IConfiguration>((options, configuration) =>
            {
                options.Authority = configuration["Authentication:Authority"];
                options.Audience = configuration["Authentication:Audience"];
                options.MapInboundClaims = false;
            });
        builder.Services.AddAuthorizationBuilder().AddPolicy("Account", policy => policy
            .RequireAuthenticatedUser().RequireAssertion(context => Subject(context.User) is { Length: > 0 and <= 265 }));

        builder.Services.AddAntiforgery(options =>
        {
            options.HeaderName = "X-XSRF-TOKEN";
            options.Cookie.Name = development ? "ShiftScheduler.Csrf" : "__Host-ShiftScheduler.Csrf";
            options.Cookie.Path = "/";
            options.Cookie.HttpOnly = true;
            options.Cookie.SameSite = SameSiteMode.Strict;
            options.Cookie.SecurePolicy = development ? CookieSecurePolicy.SameAsRequest : CookieSecurePolicy.Always;
        });
        builder.Services.AddRateLimiter(options =>
        {
            options.RejectionStatusCode = StatusCodes.Status429TooManyRequests;
            options.AddConcurrencyLimiter("capacity", policy => policy.PermitLimit = 1);
            options.AddPolicy("credentials", context => RateLimitPartition.GetFixedWindowLimiter(
                context.Connection.RemoteIpAddress?.ToString() ?? "local", _ => new FixedWindowRateLimiterOptions
                {
                    PermitLimit = 25,
                    Window = TimeSpan.FromMinutes(1),
                    QueueLimit = 0
                }));
        });
    }

    internal static void ValidateConfiguration(WebApplication app)
    {
        var authority = app.Configuration["Authentication:Authority"];
        var audience = app.Configuration["Authentication:Audience"];
        if (string.IsNullOrEmpty(authority) && string.IsNullOrEmpty(audience))
        {
            return;
        }

        if (!Uri.TryCreate(authority, UriKind.Absolute, out var issuer) || issuer.Scheme != Uri.UriSchemeHttps ||
            string.IsNullOrWhiteSpace(audience))
        {
            throw new InvalidOperationException("Configure both an HTTPS Authentication:Authority and Authentication:Audience to enable bearer authentication.");
        }
    }

    internal static async Task ProtectMutationAsync(HttpContext context, RequestDelegate next)
    {
        if (context.Request.Path.StartsWithSegments("/api"))
        {
            context.Response.Headers.CacheControl = "no-store";
        }

        if (context.Request.Path.StartsWithSegments("/api") &&
            (HttpMethods.IsPost(context.Request.Method) || HttpMethods.IsPut(context.Request.Method) ||
             HttpMethods.IsPatch(context.Request.Method) || HttpMethods.IsDelete(context.Request.Method)) &&
            (IsCookie(context.User) || context.GetEndpoint()?.Metadata.GetMetadata<RequiresBrowserToken>() is not null))
        {
            var antiforgery = context.RequestServices.GetRequiredService<IAntiforgery>();
            try
            {
                await antiforgery.ValidateRequestAsync(context);
            }
            catch (AntiforgeryValidationException)
            {
                await Results.Problem(statusCode: 400, title: "The request could not be verified",
                    detail: "Refresh the page and try again.").ExecuteAsync(context);
                return;
            }
        }

        await next(context);
    }

    internal static bool IsCookie(ClaimsPrincipal principal) =>
        principal.Identities.Any(identity => identity.AuthenticationType == IdentityConstants.ApplicationScheme);

    internal static bool TryGetAccountId(ClaimsPrincipal user, out Guid accountId)
    {
        accountId = default;
        return IsCookie(user) && Guid.TryParse(user.FindFirstValue(ClaimTypes.NameIdentifier), out accountId);
    }

    internal static string OwnerKey(ClaimsPrincipal principal) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(Subject(principal)!)));

    private static string? Subject(ClaimsPrincipal principal) =>
        IsCookie(principal) && principal.FindFirstValue(ClaimTypes.NameIdentifier) is { } id
            ? $"identity:{id}"
            : principal.FindFirstValue("sub");

    private static string SelectScheme(HttpContext context)
    {
        var configuration = context.RequestServices.GetRequiredService<IConfiguration>();
        if (context.Request.Headers.Authorization.ToString().StartsWith("Bearer ", StringComparison.OrdinalIgnoreCase) &&
            !string.IsNullOrEmpty(configuration["Authentication:Authority"]))
        {
            return JwtBearerDefaults.AuthenticationScheme;
        }

        if (context.RequestServices.GetRequiredService<IWebHostEnvironment>().IsDevelopment() &&
            configuration.GetValue<bool>("Authentication:EnableDevelopmentHeader") &&
            context.Request.Headers.ContainsKey(DevelopmentHeader))
        {
            return DevelopmentScheme;
        }

        return IdentityConstants.ApplicationScheme;
    }
}

internal sealed class RequiresBrowserToken;

internal sealed class DevelopmentOrganizerHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, IWebHostEnvironment environment)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!environment.IsDevelopment() ||
            (Context.Connection.RemoteIpAddress is { } address && !IPAddress.IsLoopback(address)) ||
            !Request.Headers.TryGetValue(OrganizerIdentity.DevelopmentHeader, out var values) ||
            values.Count != 1 || values[0] is not { Length: > 0 and <= 64 } subject ||
            !subject.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var identity = new ClaimsIdentity([new Claim("sub", subject)], Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}
