using System.Net;
using System.Net.Http.Json;
using Microsoft.AspNetCore.Hosting;
using Microsoft.AspNetCore.Mvc.Testing;
using Microsoft.AspNetCore.TestHost;
using Microsoft.Data.SqlClient;
using Microsoft.EntityFrameworkCore;
using Microsoft.EntityFrameworkCore.Diagnostics;
using Microsoft.Extensions.Configuration;
using Microsoft.Extensions.DependencyInjection;
using Microsoft.Extensions.DependencyInjection.Extensions;
using ShiftScheduler.Api.Data;
using ShiftScheduler.Api.Endpoints;
using ShiftScheduler.Api.Jobs;
using ShiftScheduler.Optimization;
using ShiftScheduler.Scheduling;

namespace ShiftScheduler.Api.Tests;

internal sealed class TestDatabase : IAsyncDisposable
{
    private readonly string? _directory;
    private readonly string _connection;
    private readonly bool _sqlServer = Environment.GetEnvironmentVariable("SHIFT_SCHEDULER_TEST_PROVIDER") == "SqlServer";

    internal TestDatabase()
    {
        if (_sqlServer)
        {
            var server = Environment.GetEnvironmentVariable("SHIFT_SCHEDULER_SQLSERVER_TEST_CONNECTION")
                ?? throw new InvalidOperationException("Set SHIFT_SCHEDULER_SQLSERVER_TEST_CONNECTION to the SQL Server Developer instance.");
            _connection = new SqlConnectionStringBuilder(server) { InitialCatalog = $"ShiftScheduler_Test_{Guid.NewGuid():N}" }.ToString();
        }
        else
        {
            _directory = Path.Combine(Path.GetTempPath(), $"shift-scheduler-test-{Guid.NewGuid():N}");
            Directory.CreateDirectory(_directory);
            _connection = $"Data Source={Path.Combine(_directory, "scheduling.db")};Foreign Keys=True;Pooling=False";
        }
    }

    internal WebApplicationFactory<Program> Host(bool worker = true, IScheduleRunner? runner = null,
        SaveChangesInterceptor? interceptor = null, string environment = "Development") =>
        new Factory(_connection, _sqlServer, worker, runner, interceptor, environment);

    internal SchedulingDbContext Open() => _sqlServer
        ? new SqlServerSchedulingDbContext(new DbContextOptionsBuilder<SqlServerSchedulingDbContext>().UseSqlServer(_connection).Options)
        : new SqliteSchedulingDbContext(new DbContextOptionsBuilder<SqliteSchedulingDbContext>().UseSqlite(_connection).Options);

    public async ValueTask DisposeAsync()
    {
        if (_directory is not null)
        {
            Directory.Delete(_directory, recursive: true);
        }
        else
        {
            await using var db = Open();
            await db.Database.EnsureDeletedAsync();
        }
    }

    private sealed class Factory(string connection, bool sqlServer, bool worker, IScheduleRunner? runner,
        SaveChangesInterceptor? interceptor, string environment) : WebApplicationFactory<Program>
    {
        protected override void ConfigureWebHost(IWebHostBuilder builder)
        {
            builder.UseEnvironment(environment);
            builder.ConfigureAppConfiguration((_, configuration) => configuration.AddInMemoryCollection(new Dictionary<string, string?>
            {
                ["Demo:EnableGuest"] = "true",
                ["Database:Provider"] = sqlServer ? "SqlServer" : "Sqlite",
                ["Database:AutoMigrate"] = "true",
                ["ConnectionStrings:Scheduling"] = connection,
                ["Jobs:Enabled"] = worker.ToString(),
                ["Authentication:EnableDevelopmentHeader"] = "true",
                ["Authentication:Authority"] = "https://issuer.example.invalid",
                ["Authentication:Audience"] = "shift-scheduler-tests",
                ["Logging:LogLevel:Default"] = "Warning"
            }));
            builder.ConfigureTestServices(services =>
            {
                if (runner is not null)
                {
                    services.RemoveAll<IScheduleRunner>();
                    services.AddSingleton(runner);
                }
                if (interceptor is not null)
                {
                    if (sqlServer)
                    {
                        services.ConfigureDbContext<SqlServerSchedulingDbContext>(options => options.AddInterceptors(interceptor));
                    }
                    else
                    {
                        services.ConfigureDbContext<SqliteSchedulingDbContext>(options => options.AddInterceptors(interceptor));
                    }
                }
            });
        }
    }
}

internal sealed record Workflow(Guid OrganizationId, Guid PeriodId, Guid MemberId, Guid ShiftId, string ETag)
{
    internal string Path => $"/api/organizations/{OrganizationId}/periods/{PeriodId}";
    internal string AvailabilityPath => $"{Path}/members/{MemberId}/availability";
}

internal static class TestRequests
{
    internal const string Operator = "organizer-one";
    internal static readonly DateTimeOffset Start = new(2027, 2, 6, 15, 0, 0, TimeSpan.Zero);
    internal static readonly TimeWindow Window = new(Start, Start.AddHours(2));

    internal static HttpClient Organizer(this WebApplicationFactory<Program> host, string identity = Operator)
    {
        var client = host.CreateClient();
        client.DefaultRequestHeaders.Add("X-Development-Organizer", identity);
        return client;
    }

    internal static async Task<Workflow> CreateWorkflowAsync(HttpClient client, int staffing = 1)
    {
        var organization = await Read<OrganizationResponse>(await client.PostAsJsonAsync("/api/organizations", new NameRequest("Volunteer team")));
        var orgPath = $"/api/organizations/{organization.Id}";
        var member = await Read<MemberResponse>(await client.PostAsJsonAsync($"{orgPath}/members", new RegisterMemberRequest("Test Member", ["desk"])));
        using var created = await client.PostAsJsonAsync($"{orgPath}/periods", new NameRequest("Open house"));
        var period = await Read<PeriodResponse>(created);
        var path = $"{orgPath}/periods/{period.Id}";
        using var shiftResponse = await Send(client, HttpMethod.Post, $"{path}/shifts", ETag(created),
            new DefineShiftRequest("Check-in", Start, Start.AddHours(1), [new("desk", staffing)]));
        var shift = await Read<ShiftResponse>(shiftResponse);
        using var submission = await Send(client, HttpMethod.Put, $"{path}/members/{member.Id}/availability", ETag(shiftResponse),
            new SubmitAvailabilityRequest([Window], [new(shift.Id, 3)]));
        await Read<AvailabilityResponse>(submission);
        return new(organization.Id, period.Id, member.Id, shift.Id, ETag(submission));
    }

    internal static Task<HttpResponseMessage> Submit(HttpClient client, Workflow workflow, int budget = 1500) =>
        Send(client, HttpMethod.Post, $"{workflow.Path}/jobs", workflow.ETag, new ScheduleJobRequest(budget));

    internal static async Task<HttpResponseMessage> Send<T>(HttpClient client, HttpMethod method, string path, string? etag, T body)
    {
        using var request = new HttpRequestMessage(method, path) { Content = JsonContent.Create(body, options: ScheduleJson.Options) };
        if (etag is not null)
        {
            request.Headers.TryAddWithoutValidation("If-Match", etag);
        }
        return await client.SendAsync(request, TestContext.Current.CancellationToken);
    }

    internal static async Task<JobResponse> WaitForJob(HttpClient client, string url)
    {
        using var timeout = CancellationTokenSource.CreateLinkedTokenSource(TestContext.Current.CancellationToken);
        timeout.CancelAfter(TimeSpan.FromSeconds(15));
        while (true)
        {
            using var response = await client.GetAsync(url, timeout.Token);
            var job = await Read<JobResponse>(response);
            if (job.State is JobState.Completed or JobState.Failed or JobState.Cancelled)
            {
                return job;
            }
            await Task.Delay(40, timeout.Token);
        }
    }

    internal static string ETag(HttpResponseMessage response) => response.Headers.ETag?.Tag
        ?? throw new InvalidDataException("Expected a revision ETag.");

    internal static string Location(HttpResponseMessage response) => response.Headers.Location?.ToString()
        ?? throw new InvalidDataException("Expected a Location header.");

    internal static async Task<T> Read<T>(HttpResponseMessage response)
    {
        Assert.True(response.IsSuccessStatusCode, await response.Content.ReadAsStringAsync(TestContext.Current.CancellationToken));
        return (await response.Content.ReadFromJsonAsync<T>(ScheduleJson.Options, TestContext.Current.CancellationToken))!;
    }
}

internal sealed class DelegateRunner(Func<SchedulingProblem, HybridResult> run) : IScheduleRunner
{
    public Task<HybridResult> RunAsync(SchedulingProblem problem, TimeSpan budget, CancellationToken cancellationToken) =>
        Task.FromResult(run(problem));
}

internal sealed class PausedRunner : IScheduleRunner
{
    private readonly TaskCompletionSource _started = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _release = new(TaskCreationOptions.RunContinuationsAsynchronously);
    private readonly TaskCompletionSource _cancelled = new(TaskCreationOptions.RunContinuationsAsynchronously);
    internal Task Started => _started.Task.WaitAsync(TimeSpan.FromSeconds(10));
    internal Task Cancelled => _cancelled.Task.WaitAsync(TimeSpan.FromSeconds(10));
    internal void Release() => _release.TrySetResult();

    public async Task<HybridResult> RunAsync(SchedulingProblem problem, TimeSpan budget, CancellationToken cancellationToken)
    {
        _started.TrySetResult();
        try
        {
            await _release.Task.WaitAsync(cancellationToken);
            return HybridScheduler.Solve(problem, budget, cancellationToken);
        }
        catch (OperationCanceledException)
        {
            _cancelled.TrySetResult();
            throw;
        }
    }
}

internal sealed class FailAssignmentInsert : SaveChangesInterceptor
{
    public override ValueTask<InterceptionResult<int>> SavingChangesAsync(DbContextEventData eventData,
        InterceptionResult<int> result, CancellationToken cancellationToken = default)
    {
        if (eventData.Context!.ChangeTracker.Entries<DraftAssignment>().Any(row => row.State == EntityState.Added))
        {
            throw new InvalidOperationException("Injected failure after saving the draft row inside its transaction.");
        }
        return ValueTask.FromResult(result);
    }
}
