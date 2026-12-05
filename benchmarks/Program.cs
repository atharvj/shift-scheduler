using System.Diagnostics;
using System.Runtime.InteropServices;
using System.Text.Json;
using ShiftScheduler.Benchmarks;
using ShiftScheduler.Optimization;
using ShiftScheduler.Scheduling;

if (args is not [_] && args is not [_, "--hybrid"])
{
    Console.Error.WriteLine("Usage: ShiftScheduler.Benchmarks <settings.json> [--hybrid]");
    return 2;
}

var compareHybrid = args.Length == 2;
var settingsPath = Path.GetFullPath(args[0]);
var settings = ReadJson<BenchmarkSettings>(settingsPath);
if (settings.Trials < 1 || !double.IsFinite(settings.SolverSeconds) ||
    settings.SolverSeconds is < 0.001 or > 300 || settings.Sizes.Any(size => size.Members < 2 || size.Shifts < 1))
{
    Console.Error.WriteLine("Use at least one trial, a 0.001–300 second solver limit and at least two members and one shift per size.");
    return 2;
}

var limit = TimeSpan.FromSeconds(settings.SolverSeconds);
var datasets = settings.Examples.Select(example => new Dataset(Path.GetFileNameWithoutExtension(example), null,
        ReadJson<SchedulingProblem>(Path.Combine(Path.GetDirectoryName(settingsPath)!, example))))
    .Concat(from size in settings.Sizes
            from seed in settings.Seeds
            select new Dataset($"synthetic-{size.Members}x{size.Shifts}", seed, SyntheticProblems.Generate(size, seed)))
    .ToArray();
if (datasets.Length == 0)
{
    Console.Error.WriteLine("Configure at least one benchmark dataset.");
    return 2;
}

var warmup = datasets[0].Problem;
CpSatScheduler.Solve(warmup, limit);
GreedyScheduler.Solve(warmup);
if (compareHybrid)
{
    CpSatScheduler.SolveBudgeted(warmup, limit);
    HybridScheduler.Solve(warmup, limit);
}

var rows = new List<BenchmarkRow>();
foreach (var dataset in datasets)
{
    for (var trial = 1; trial <= settings.Trials; trial++)
    {
        if (compareHybrid)
        {
            var algorithms = new[] { "greedy", "cp-sat", "cp-sat-budgeted", "hybrid" };
            var rotation = (trial - 1) % algorithms.Length;
            foreach (var algorithm in algorithms.Skip(rotation).Concat(algorithms.Take(rotation)))
            {
                rows.Add(Measure(dataset, trial, algorithm, limit));
            }
        }
        else
        {
            var algorithms = trial % 2 == 1 ? new[] { "greedy", "cp-sat" } : new[] { "cp-sat", "greedy" };
            foreach (var algorithm in algorithms)
            {
                rows.Add(Measure(dataset, trial, algorithm, limit));
            }
        }
    }
}

var report = new
{
    environment = new
    {
        runtime = RuntimeInformation.FrameworkDescription,
        runtimeIdentifier = RuntimeInformation.RuntimeIdentifier,
        operatingSystem = RuntimeInformation.OSDescription,
        logicalProcessors = Environment.ProcessorCount,
        orToolsAssemblyVersion = typeof(Google.OrTools.Sat.CpSolver).Assembly.GetName().Version!.ToString()
    },
    settings,
    solverWorkers = 1,
    solverSeed = CpSatScheduler.RandomSeed,
    rows
};
Console.WriteLine(JsonSerializer.Serialize(report, ScheduleJson.Options));
return rows.Any(row => row.Status is ScheduleStatus.InvalidInput or ScheduleStatus.SolverError) ? 1 : 0;

static T ReadJson<T>(string path) =>
    JsonSerializer.Deserialize<T>(File.ReadAllText(path), ScheduleJson.Options)
    ?? throw new InvalidDataException($"Expected content in '{path}'.");

static BenchmarkRow Measure(Dataset dataset, int trial, string algorithm, TimeSpan budget)
{
    var start = Stopwatch.GetTimestamp();
    HybridResult? hybrid = null;
    var result = algorithm switch
    {
        "greedy" => GreedyScheduler.Solve(dataset.Problem),
        "cp-sat" => CpSatScheduler.Solve(dataset.Problem, budget),
        "cp-sat-budgeted" => CpSatScheduler.SolveBudgeted(dataset.Problem, budget),
        "hybrid" => (hybrid = HybridScheduler.Solve(dataset.Problem, budget)).Selected,
        _ => throw new ArgumentOutOfRangeException(nameof(algorithm))
    };
    var elapsed = Stopwatch.GetElapsedTime(start);
    var quality = result.Validation?.Quality;
    var required = dataset.Problem.Shifts.Sum(shift => shift.Requirements.Sum(requirement => (long)requirement.Count));
    var comparableObjective = result.Validation is { IsValid: true, Quality: not null }
        ? quality!.WorkloadRangeMinutes * ScheduleQuality.FairnessWeight(required) - quality.PreferencePoints
        : (long?)null;

    return new(dataset.Name, dataset.Seed, dataset.Problem.Members.Count, dataset.Problem.Shifts.Count, trial,
        algorithm, result.Status, elapsed.TotalMilliseconds, quality?.FilledPositions ?? 0, required,
        result.Validation?.Issues.Count, quality?.WorkloadRangeMinutes, quality?.PreferencePoints,
        comparableObjective, hybrid?.SolverStatistics ?? result.Solver, hybrid?.Source, hybrid?.SolverStatus, hybrid?.ProvenOptimal);
}

internal sealed record BenchmarkSettings(int Trials, double SolverSeconds, int[] Seeds, ProblemSize[] Sizes, string[] Examples);
internal sealed record ProblemSize(int Members, int Shifts);
internal sealed record Dataset(string Name, int? Seed, SchedulingProblem Problem);

internal sealed record BenchmarkRow(
    string Dataset, int? Seed, int Members, int Shifts, int Trial, string Algorithm, ScheduleStatus Status,
    double ElapsedMilliseconds, long FilledPositions, long RequiredPositions, int? ValidationIssues,
    long? WorkloadRangeMinutes, long? PreferencePoints, long? ComparableObjective, SolverStatistics? Solver,
    SolutionSource? SolutionSource, ScheduleStatus? CpSatStatus, bool? ProvenOptimal);
