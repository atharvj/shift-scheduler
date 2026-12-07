using System.Diagnostics;
using Google.OrTools.Sat;
using ShiftScheduler.Scheduling;

namespace ShiftScheduler.Optimization;

public static class CpSatScheduler
{
    public static readonly TimeSpan DefaultSolveTime = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan MaximumSolveTime = TimeSpan.FromMinutes(5);
    public const int RandomSeed = 1;

    public static SolveResult Solve(SchedulingProblem problem, TimeSpan? solveTime = null) =>
        SolveCore(problem, solveTime ?? DefaultSolveTime, null, null, CancellationToken.None);

    public static SolveResult SolveBudgeted(SchedulingProblem problem, TimeSpan budget) =>
        SolveWithinBudget(problem, budget, null, CancellationToken.None);

    internal static SolveResult SolveWithinBudget(SchedulingProblem problem, TimeSpan budget,
        IReadOnlyList<Assignment>? hint, CancellationToken cancellationToken) =>
        SolveCore(problem, budget, hint, Stopwatch.GetTimestamp(), cancellationToken);

    internal static SolveResult SolveCapacity(SchedulingProblem problem, TimeSpan budget,
        IReadOnlyList<Assignment> hint, CancellationToken cancellationToken) =>
        SolveCore(problem, budget, hint, Stopwatch.GetTimestamp(), cancellationToken, allowShortages: true);

    private static SolveResult SolveCore(SchedulingProblem problem, TimeSpan limit,
        IReadOnlyList<Assignment>? hint, long? started, CancellationToken cancellationToken, bool allowShortages = false)
    {
        cancellationToken.ThrowIfCancellationRequested();
        var issues = ProblemValidator.Validate(problem);
        if (issues.Count > 0)
        {
            return new(ScheduleStatus.InvalidInput, [], issues);
        }

        if (limit <= TimeSpan.Zero || limit > MaximumSolveTime)
        {
            return new(ScheduleStatus.InvalidInput, [],
                [new("solve_limit", $"Use a positive solver limit of at most {MaximumSolveTime.TotalSeconds} seconds.")]);
        }

        var lockIssues = ScheduleValidator.ValidateLocks(problem);
        if (lockIssues.Count > 0)
        {
            return new(ScheduleStatus.Infeasible, [],
                lockIssues.Select(issue => new SchedulingIssue("locked_conflict",
                    $"{issue.Message} Unlock the conflicting assignment or update the member's availability.")).ToArray());
        }

        var locked = problem.LockedAssignments?.ToHashSet();
        var model = new CpModel();
        var demands = StaffingDemand.FromProblem(problem, cancellationToken);
        var hinted = hint?.ToHashSet();
        var choicesByMember = problem.Members.ToDictionary(member => member.Id, _ => new List<Choice>(), StringComparer.Ordinal);
        foreach (var demand in demands)
        {
            cancellationToken.ThrowIfCancellationRequested();
            if (started is long start && Stopwatch.GetElapsedTime(start) >= limit)
            {
                return BudgetExpired();
            }

            var variables = new List<BoolVar>(demand.Candidates.Count);
            foreach (var member in demand.Candidates)
            {
                var assignment = new Assignment(member.Id, demand.Shift.Id, demand.Requirement.Role);
                var variable = model.NewBoolVar($"assign_{model.Model.Variables.Count}");
                choicesByMember[member.Id].Add(new(assignment, demand.Shift, variable, member.PreferenceFor(demand.Shift.Id)));
                variables.Add(variable);
                if (locked?.Contains(assignment) == true)
                {
                    model.Add(variable == 1);
                }
                if (hinted is not null)
                {
                    model.AddHint(variable, hinted.Contains(assignment) ? 1 : 0);
                }
            }

            if (allowShortages) model.Add(LinearExpr.Sum(variables) <= demand.Requirement.Count);
            else model.Add(LinearExpr.Sum(variables) == demand.Requirement.Count);
        }

        var origin = problem.Shifts.Min(shift => shift.Start);
        var horizon = (problem.Shifts.Max(shift => shift.End) - origin).Ticks / TimeSpan.TicksPerMinute;
        var loads = new List<IntVar>();
        var preferences = new List<LinearExpr>();
        foreach (var member in problem.Members)
        {
            var choices = choicesByMember[member.Id];
            cancellationToken.ThrowIfCancellationRequested();
            if (started is long start && Stopwatch.GetElapsedTime(start) >= limit)
            {
                return BudgetExpired();
            }

            var intervals = choices.Select(choice => model.NewOptionalFixedSizeIntervalVar(
                (choice.Shift.Start - origin).Ticks / TimeSpan.TicksPerMinute,
                choice.Shift.DurationMinutes, choice.Selected, $"work_{choice.Selected.Index}")).ToArray();
            if (intervals.Length > 1)
            {
                model.AddNoOverlap(intervals);
            }

            var load = model.NewIntVar(0, Math.Min(horizon, member.MaximumMinutes ?? horizon), $"load_{loads.Count}");
            model.Add(load == LinearExpr.WeightedSum(choices.Select(choice => choice.Selected),
                choices.Select(choice => choice.Shift.DurationMinutes)));
            loads.Add(load);
            preferences.AddRange(choices.Where(choice => choice.Preference > 0)
                .Select(choice => choice.Selected * choice.Preference));
        }

        var highestLoad = model.NewIntVar(0, horizon, "highest_load");
        var lowestLoad = model.NewIntVar(0, horizon, "lowest_load");
        model.AddMaxEquality(highestLoad, loads);
        model.AddMinEquality(lowestLoad, loads);

        // On feasible inputs this equals required staffing. Capping each demand also
        // keeps inflated, impossible counts from inflating the objective coefficient.
        var positions = demands.Sum(demand => (long)Math.Min(demand.Requirement.Count, demand.Candidates.Count));
        var fairnessWeight = ScheduleQuality.FairnessWeight(positions);
        var objective = (highestLoad - lowestLoad) * fairnessWeight - LinearExpr.Sum(preferences);
        if (allowShortages)
        {
            // Even a full horizon of workload imbalance must cost less than one unfilled position.
            var covered = LinearExpr.Sum(choicesByMember.Values.SelectMany(choices => choices).Select(choice => choice.Selected));
            objective -= covered * checked((horizon + 1) * fairnessWeight);
        }
        model.Minimize(objective);

        var searchLimit = started is long modelStarted ? limit - Stopwatch.GetElapsedTime(modelStarted) : limit;
        if (searchLimit <= TimeSpan.Zero)
        {
            return BudgetExpired();
        }

        using var solver = new CpSolver
        {
            StringParameters = FormattableString.Invariant(
                $"max_time_in_seconds:{searchLimit.TotalSeconds:R} num_search_workers:1 random_seed:{RandomSeed}") +
                (allowShortages ? " max_deterministic_time:0.025" : "")
        };

        var status = RunNative(solver, model, cancellationToken);
        return status switch
        {
            CpSolverStatus.Optimal or CpSolverStatus.Feasible =>
                ReadSchedule(problem, choicesByMember.Values.SelectMany(choices => choices), solver, status, allowShortages),
            CpSolverStatus.Infeasible => new(ScheduleStatus.Infeasible, [], ExplainInfeasible(demands, locked is { Count: > 0 }),
                Solver: Statistics(solver, hasSolution: false)),
            CpSolverStatus.Unknown => new(ScheduleStatus.Unknown, [],
                [new("no_solution_within_limit", "CP-SAT returned no schedule or feasibility proof within the configured search limit.")],
                Solver: Statistics(solver, hasSolution: false)),
            _ => new(ScheduleStatus.SolverError, [],
                [new("solver_model", $"CP-SAT returned {status}. {model.Validate()}")],
                Solver: Statistics(solver, hasSolution: false))
        };
    }

    internal static SolveResult BudgetExpired() => new(ScheduleStatus.Unknown, [],
        [new("budget_exhausted", "The scheduling budget expired before native search could start.")]);

    private static CpSolverStatus RunNative(CpSolver solver, CpModel model, CancellationToken cancellationToken)
    {
        if (!cancellationToken.CanBeCanceled)
        {
            return solver.Solve(model);
        }

        // Repeat the stop signal if cancellation races with the native wrapper's initialization.
        var stop = new Timer(_ => solver.StopSearch());
        try
        {
            using var registration = cancellationToken.Register(() => stop.Change(0, 10));
            cancellationToken.ThrowIfCancellationRequested();
            var result = solver.Solve(model);
            cancellationToken.ThrowIfCancellationRequested();
            return result;
        }
        finally
        {
            stop.DisposeAsync().AsTask().GetAwaiter().GetResult();
        }
    }

    private static SolveResult ReadSchedule(SchedulingProblem problem, IEnumerable<Choice> choices, CpSolver solver, CpSolverStatus status,
        bool allowShortages)
    {
        var assignments = choices.Where(choice => solver.BooleanValue(choice.Selected))
            .Select(choice => choice.Assignment).ToArray();
        var validation = allowShortages ? ScheduleValidator.ValidateCapacity(problem, assignments) : ScheduleValidator.Validate(problem, assignments);
        var statistics = Statistics(solver, hasSolution: true);
        if (!validation.IsValid)
        {
            return new(ScheduleStatus.SolverError, [],
                [new("independent_validation_failed", "The generated assignments failed the independent schedule check.")],
                validation, statistics);
        }

        return new(status == CpSolverStatus.Optimal ? ScheduleStatus.Optimal : ScheduleStatus.Feasible,
            assignments, [], validation, statistics);
    }

    private static SolverStatistics Statistics(CpSolver solver, bool hasSolution) =>
        new(solver.WallTime() * 1000, solver.NumBranches(),
            hasSolution ? solver.ObjectiveValue : null, hasSolution ? solver.BestObjectiveBound : null);

    private static IReadOnlyList<SchedulingIssue> ExplainInfeasible(StaffingDemand[] demands, bool hasLocks)
    {
        var shortages = demands.Where(demand => demand.Candidates.Count < demand.Requirement.Count)
            .Select(demand => new SchedulingIssue("qualified_staff_shortage",
                $"Shift '{demand.Shift.Id}' at {demand.Shift.Start:yyyy-MM-dd HH:mm zzz} needs {demand.Requirement.Count} " +
                $"for '{demand.Requirement.Role}'. Only {demand.Candidates.Count} qualified " +
                (demand.Candidates.Count == 1 ? "person is" : "people are") + " available for the entire shift. " +
                "Ask for additional qualified availability or revise staffing."))
            .ToArray();
        if (shortages.Length > 0)
        {
            return shortages;
        }

        foreach (var start in demands.Select(demand => demand.Shift.Start).Distinct().Order())
        {
            var active = demands.Where(demand => demand.Shift.Start <= start && start < demand.Shift.End).ToArray();
            var required = active.Sum(demand => (long)demand.Requirement.Count);
            var available = active.SelectMany(demand => demand.Candidates).DistinctBy(member => member.Id).Count();
            if (required > available)
            {
                var shiftIds = string.Join(", ", active.Select(demand => demand.Shift.Id).Distinct(StringComparer.Ordinal));
                return [new("simultaneous_staff_shortage",
                    $"At {start:yyyy-MM-dd HH:mm zzz}, {shiftIds} require {required} people simultaneously, " +
                    $"with only {available} distinct qualified and available members. Stagger the work or recruit more qualified members.")];
            }
        }

        if (hasLocks)
        {
            return [new("combined_constraints",
                "There is no complete schedule under the current assignment locks and staffing rules. Review locks on overlapping shifts, release a lock, or add qualified availability.")];
        }

        return [new("combined_constraints",
            "The availability, role coverage and overlap constraints are infeasible together. Review shifts that share eligible members, " +
            "then try adding availability or moving a shift. This check did not isolate a specific bottleneck.")];
    }

    private sealed record Choice(Assignment Assignment, Shift Shift, BoolVar Selected, int Preference);
}
