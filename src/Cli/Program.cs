using System.Globalization;
using System.Text.Json;
using ShiftScheduler.Optimization;
using ShiftScheduler.Optimization.Capacity;
using ShiftScheduler.Scheduling;

const string Usage = """
    Shift Scheduler
      solve <problem.json> [--seconds <limit>]
      greedy <problem.json>
      capacity <study.json> [--csv]
      validate <problem.json> <assignments.json>
    """;

if (args is ["--help"])
{
    Console.WriteLine(Usage);
    return 0;
}

try
{
    switch (args)
    {
        case ["solve", var problemPath]:
            return WriteSolve(CpSatScheduler.Solve(ReadProblem(problemPath)));
        case ["solve", var problemPath, "--seconds", var seconds]:
            if (!double.TryParse(seconds, NumberStyles.Float, CultureInfo.InvariantCulture, out var limit) ||
                !double.IsFinite(limit) || limit <= 0 || limit > CpSatScheduler.MaximumSolveTime.TotalSeconds)
            {
                return WriteSolve(new(ScheduleStatus.InvalidInput, [],
                    [new("solve_limit", "Use a positive solver limit of at most 300 seconds.")]));
            }
            return WriteSolve(CpSatScheduler.Solve(ReadProblem(problemPath), TimeSpan.FromSeconds(limit)));
        case ["capacity", var studyPath]:
            return RunCapacity(studyPath, asCsv: false);
        case ["capacity", var studyPath, "--csv"]:
            return RunCapacity(studyPath, asCsv: true);
        case ["greedy", var problemPath]:
            return WriteSolve(GreedyScheduler.Solve(ReadProblem(problemPath)));
        case ["validate", var problemPath, var assignmentsPath]:
            var validation = ScheduleValidator.Validate(ReadProblem(problemPath),
                ReadJson<Assignment[]>(assignmentsPath));
            WriteJson(validation);
            return validation.Quality is null ? 2 : validation.IsValid ? 0 : 1;
        default:
            Console.Error.WriteLine(Usage);
            return 2;
    }
}
catch (Exception exception) when (exception is JsonException or IOException or UnauthorizedAccessException)
{
    return WriteSolve(new(ScheduleStatus.InvalidInput, [], [new("input_file", exception.Message)]));
}

static int RunCapacity(string path, bool asCsv)
{
    var study = ReadJson<CapacityStudy>(path) ?? throw new JsonException("Expected a capacity study object.");
    if (study.Validate() is { } error)
    {
        Console.Error.WriteLine(error);
        return 2;
    }

    var report = CapacitySimulator.Run(study);
    if (asCsv) Console.Write(report.ToCsv());
    else WriteJson(report);
    return 0;
}

static SchedulingProblem ReadProblem(string path) =>
    ReadJson<SchedulingProblem>(path) ?? throw new JsonException("Expected a scheduling problem object.");

static T? ReadJson<T>(string path)
{
    using var stream = File.OpenRead(path);
    return JsonSerializer.Deserialize<T>(stream, ScheduleJson.Options);
}

static void WriteJson<T>(T value) =>
    Console.WriteLine(JsonSerializer.Serialize(value, ScheduleJson.Options));

static int WriteSolve(SolveResult result)
{
    WriteJson(result);
    return result.Status switch
    {
        ScheduleStatus.Optimal or ScheduleStatus.Feasible => 0,
        ScheduleStatus.InvalidInput => 2,
        ScheduleStatus.SolverError => 3,
        _ => 1
    };
}
