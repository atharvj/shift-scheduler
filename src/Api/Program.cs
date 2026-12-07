using Microsoft.AspNetCore.Routing;
using Microsoft.EntityFrameworkCore;
using ShiftScheduler.Api;
using ShiftScheduler.Api.Data;
using ShiftScheduler.Api.Endpoints;
using ShiftScheduler.Api.Jobs;
using ShiftScheduler.Scheduling;

var builder = WebApplication.CreateBuilder(args);
builder.Services.AddProblemDetails();
builder.Services.AddOpenApi();
builder.Services.Configure<RouteHandlerOptions>(options => options.ThrowOnBadRequest = true);
builder.Services.ConfigureHttpJsonOptions(options =>
{
    options.SerializerOptions.PropertyNameCaseInsensitive = false;
    options.SerializerOptions.RespectRequiredConstructorParameters = true;
    options.SerializerOptions.AllowDuplicateProperties = false;
    options.SerializerOptions.UnmappedMemberHandling = ScheduleJson.Options.UnmappedMemberHandling;
    foreach (var converter in ScheduleJson.Options.Converters)
    {
        options.SerializerOptions.Converters.Add(converter);
    }
});
OrganizerIdentity.Configure(builder);
builder.Services.AddSchedulingDatabase();
builder.Services.AddSingleton(TimeProvider.System);
builder.Services.AddSingleton<JobSignal>();
builder.Services.AddSingleton<IScheduleRunner, HybridScheduleRunner>();
builder.Services.AddHostedService<SchedulingWorker>();

var app = builder.Build();
OrganizerIdentity.ValidateConfiguration(app);
app.UseExceptionHandler(error => error.Run(context =>
{
    var badRequest = context.Features.Get<Microsoft.AspNetCore.Diagnostics.IExceptionHandlerFeature>()?.Error
        as BadHttpRequestException;
    return Results.Problem(statusCode: badRequest?.StatusCode ?? StatusCodes.Status500InternalServerError,
        detail: badRequest is null ? null : "Check the request JSON, required fields and URL parameters.")
        .ExecuteAsync(context);
}));
if (!app.Environment.IsDevelopment())
{
    app.UseHsts();
}
var serveWeb = app.Environment.WebRootPath is { } webRoot && File.Exists(Path.Combine(webRoot, "index.html"));
if (serveWeb)
{
    app.UseDefaultFiles();
    app.UseStaticFiles();
}
app.UseStatusCodePages();
app.UseAuthentication();
app.Use(OrganizerIdentity.ProtectMutationAsync);
app.UseAuthorization();
app.UseRateLimiter();
app.MapAccountEndpoints();

if (app.Environment.IsDevelopment())
{
    app.MapOpenApi();
}

var api = app.MapGroup("/api").RequireAuthorization("Account");
api.MapOrganizationEndpoints();
api.MapPeriodEndpoints();
api.MapJobEndpoints();
api.MapMemberEndpoints();
api.MapPublicationEndpoints();
api.MapCalendarEndpoints();
api.MapCapacityEndpoints();
api.MapRevisionEndpoints();
if (serveWeb)
{
    app.MapFallback("/api/{**path}", () => Results.NotFound());
    app.MapFallbackToFile("index.html");
}

if (app.Configuration.GetValue("Database:AutoMigrate", app.Environment.IsDevelopment()))
{
    await using var scope = app.Services.CreateAsyncScope();
    await scope.ServiceProvider.GetRequiredService<SchedulingDbContext>().Database.MigrateAsync();
}

await app.RunAsync();

public partial class Program;
