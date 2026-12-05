using System.Globalization;
using ShiftScheduler.Scheduling;

namespace ShiftScheduler.Api.Endpoints;

public sealed record NameRequest(string Name);
public sealed record RegisterMemberRequest(string Name, IReadOnlyList<string> Roles);
public sealed record DefineShiftRequest(string Name, DateTimeOffset Start, DateTimeOffset End, IReadOnlyList<RoleRequirement> Requirements);
public sealed record SubmitAvailabilityRequest(IReadOnlyList<TimeWindow> Windows, IReadOnlyList<PreferenceInput>? Preferences = null);
public sealed record PreferenceInput(Guid ShiftId, int Points);
public sealed record ScheduleJobRequest(int BudgetMilliseconds = 1500);
public sealed record OrganizationResponse(Guid Id, string Name, bool IsDemo = false);
public sealed record MemberResponse(Guid Id, string Name, IReadOnlyList<string> Roles);
public sealed record PeriodResponse(Guid Id, string Name, Guid Revision);
public sealed record ShiftResponse(Guid Id, string Name, DateTimeOffset Start, DateTimeOffset End, IReadOnlyList<RoleRequirement> Requirements);
public sealed record PeriodDetails(Guid Id, string Name, Guid Revision, IReadOnlyList<ShiftResponse> Shifts,
    IReadOnlyList<Guid>? RespondedMemberIds = null);
public sealed record AvailabilityResponse(Guid MemberId, IReadOnlyList<TimeWindow> Windows, IReadOnlyList<PreferenceInput> Preferences, Guid Revision, bool Submitted = false);

internal static class ApiInput
{
    internal static bool ValidName(string? name) =>
        name is { Length: > 0 and <= 120 } && !string.IsNullOrWhiteSpace(name) && !name.Any(char.IsControl);

    internal static bool ValidRole(string? role) =>
        role is { Length: > 0 and <= 48 } && char.IsAsciiLetterLower(role[0]) &&
        role.All(c => char.IsAsciiLetterLower(c) || char.IsAsciiDigit(c) || c == '-');

    internal static bool ValidWindow(DateTimeOffset start, DateTimeOffset end) =>
        start < end && start.UtcTicks % TimeSpan.TicksPerMinute == 0 && end.UtcTicks % TimeSpan.TicksPerMinute == 0;

    internal static long Minute(DateTimeOffset timestamp) => timestamp.ToUnixTimeSeconds() / 60;
    internal static DateTimeOffset FromMinute(long timestamp) => DateTimeOffset.FromUnixTimeSeconds(timestamp * 60);

    internal static IResult Invalid(string field, string detail) =>
        Results.ValidationProblem(new Dictionary<string, string[]> { [field] = [detail] });

    internal static IResult? ReadRevision(HttpRequest request, out Guid revision)
    {
        revision = default;
        var values = request.Headers.IfMatch;
        if (values.Count == 0)
        {
            return Results.Problem(statusCode: 428, title: "An input revision is required",
                detail: "Fetch the period and send its ETag in If-Match.");
        }

        return values.Count == 1 && values[0] is { Length: 38 } header &&
               header[0] == '"' && header[^1] == '"' && Guid.TryParseExact(header[1..^1], "D", out revision)
            ? null
            : Invalid("If-Match", "Use a single strong ETag from the period's latest response.");
    }

    internal static void SetRevision(HttpResponse response, Guid revision) =>
        response.Headers.ETag = string.Create(CultureInfo.InvariantCulture, $"\"{revision:D}\"");

    internal static IResult StaleRevision() =>
        Results.Problem(statusCode: 412, title: "The scheduling inputs have changed",
            detail: "Fetch the current period and review your changes before retrying.");
}
