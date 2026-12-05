using System.Net;
using System.Security.Claims;
using System.Security.Cryptography;
using System.Text;
using System.Text.Encodings.Web;
using Microsoft.AspNetCore.Authentication;
using Microsoft.AspNetCore.Authentication.JwtBearer;
using Microsoft.Extensions.Options;

namespace ShiftScheduler.Api;

internal static class OrganizerIdentity
{
    private const string PolicyScheme = "OrganizerAuthentication";
    private const string DevelopmentScheme = "DevelopmentOrganizer";

    internal static void Configure(WebApplicationBuilder builder)
    {
        var authentication = builder.Services.AddAuthentication(PolicyScheme)
            .AddPolicyScheme(PolicyScheme, null, options =>
            {
                options.ForwardDefaultSelector = context => UsesDevelopmentHeader(
                    context.RequestServices.GetRequiredService<IWebHostEnvironment>(),
                    context.RequestServices.GetRequiredService<IConfiguration>())
                    ? DevelopmentScheme
                    : JwtBearerDefaults.AuthenticationScheme;
            })
            .AddJwtBearer();
        if (builder.Environment.IsDevelopment())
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

        builder.Services.AddAuthorizationBuilder().AddPolicy("Organizer", policy =>
            policy.RequireAuthenticatedUser().RequireAssertion(context =>
                context.User.FindFirst("sub")?.Value is { Length: > 0 and <= 256 }));
    }

    internal static void ValidateConfiguration(WebApplication app)
    {
        if (UsesDevelopmentHeader(app.Environment, app.Configuration))
        {
            return;
        }

        var authority = app.Configuration["Authentication:Authority"];
        if (!Uri.TryCreate(authority, UriKind.Absolute, out var issuer) || issuer.Scheme != Uri.UriSchemeHttps ||
            string.IsNullOrWhiteSpace(app.Configuration["Authentication:Audience"]))
        {
            throw new InvalidOperationException("Configure an HTTPS Authentication:Authority and Authentication:Audience.");
        }
    }

    private static bool UsesDevelopmentHeader(IWebHostEnvironment environment, IConfiguration configuration) =>
        environment.IsDevelopment() && configuration.GetValue<bool>("Authentication:EnableDevelopmentHeader");

    internal static string OwnerKey(ClaimsPrincipal principal) =>
        Convert.ToHexString(SHA256.HashData(Encoding.UTF8.GetBytes(principal.FindFirst("sub")!.Value)));
}

internal sealed class DevelopmentOrganizerHandler(
    IOptionsMonitor<AuthenticationSchemeOptions> options, ILoggerFactory logger, UrlEncoder encoder, IWebHostEnvironment environment)
    : AuthenticationHandler<AuthenticationSchemeOptions>(options, logger, encoder)
{
    protected override Task<AuthenticateResult> HandleAuthenticateAsync()
    {
        if (!environment.IsDevelopment() ||
            (Context.Connection.RemoteIpAddress is { } address && !IPAddress.IsLoopback(address)) ||
            !Request.Headers.TryGetValue("X-Development-Organizer", out var values) ||
            values.Count != 1 || values[0] is not { Length: > 0 and <= 64 } subject ||
            !subject.All(c => char.IsAsciiLetterOrDigit(c) || c is '-' or '_'))
        {
            return Task.FromResult(AuthenticateResult.NoResult());
        }

        var identity = new ClaimsIdentity([new Claim("sub", subject)], Scheme.Name);
        return Task.FromResult(AuthenticateResult.Success(new(new ClaimsPrincipal(identity), Scheme.Name)));
    }
}
