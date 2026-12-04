using Google.OrTools.Sat;
using ShiftScheduler.Scheduling;

namespace ShiftScheduler.Optimization;

public static class CpSatScheduler
{
    public static readonly TimeSpan DefaultSolveTime = TimeSpan.FromSeconds(5);
    public static readonly TimeSpan MaximumSolveTime = TimeSpan.FromMinutes(5);
    public const int RandomSeed = 1;

    public static SolveResult Solve(SchedulingProblem problem, TimeSpan? solveTime = null)
    {
        var issues = ProblemValidator.Validate(problem);
        if (issues.Count > 0)
        {
            return new(ScheduleStatus.InvalidInput, [], issues);
        }

        var limit = solveTime ?? DefaultSolveTime;
        if (limit <= TimeSpan.Zero || limit > MaximumSolveTime)
        {
            return new(ScheduleStatus.InvalidInput, [],
                [new("solve_limit", $"Use a positive solver limit of at most {MaximumSolveTime.TotalSeconds} seconds.")]);
        }

        var model = new CpModel();
        var demands = StaffingDemand.FromProblem(problem);
        var choicesByMember = problem.Members.ToDictionary(member => member.Id, _ => new List<Choice>(), StringComparer.Ordinal);
        foreach (var demand in demands)
        {
            var variables = new List<BoolVar>(demand.Candidates.Count);
            foreach (var member in demand.Candidates)
            {
                var assignment = new Assignment(member.Id, demand.Shift.Id, demand.Requirement.Role);
                var variable = model.NewBoolVar($"assign_{model.Model.Variables.Count}");
                choicesByMember[member.Id].Add(new(assignment, demand.Shift, variable, member.PreferenceFor(demand.Shift.Id)));
                variables.Add(variable);
            }

            model.Add(LinearExpr.Sum(variables) == demand.Requirement.Count);
        }

        var origin = problem.Shifts.Min(shift => shift.Start);
        var horizon = (problem.Shifts.Max(shift => shift.End) - origin).Ticks / TimeSpan.TicksPerMinute;
        var loads = new List<IntVar>();
        var preferences = new List<LinearExpr>();
        foreach (var choices in choicesByMember.Values)
        {
            var intervals = choices.Select(choice => model.NewOptionalFixedSizeIntervalVar(
                (choice.Shift.Start - origin).Ticks / TimeSpan.TicksPerMinute,
                choice.Shift.DurationMinutes, choice.Selected, $"work_{choice.Selected.Index}")).ToArray();
            if (intervals.Length > 1)
            {
                model.AddNoOverlap(intervals);
            }

            var load = model.NewIntVar(0, horizon, $"load_{loads.Count}");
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
        model.Minimize((highestLoad - lowestLoad) * ScheduleQuality.FairnessWeight(positions) -
            LinearExpr.Sum(preferences));

        using var solver = new CpSolver
        {
            StringParameters = FormattableString.Invariant(
                $"max_time_in_seconds:{limit.TotalSeconds:R} num_search_workers:1 random_seed:{RandomSeed}")
        };

        var status = solver.Solve(model);
        return status switch
        {
            CpSolverStatus.Optimal or CpSolverStatus.Feasible =>
                ReadSchedule(problem, choicesByMember.Values.SelectMany(choices => choices), solver, status),
            CpSolverStatus.Infeasible => new(ScheduleStatus.Infeasible, [], ExplainInfeasible(demands),
                Solver: Statistics(solver, hasSolution: false)),
            CpSolverStatus.Unknown => new(ScheduleStatus.Unknown, [],
                [new("no_solution_within_limit", "CP-SAT returned no schedule or feasibility proof within the configured search limit.")],
                Solver: Statistics(solver, hasSolution: false)),
            _ => new(ScheduleStatus.SolverError, [],
                [new("solver_model", $"CP-SAT returned {status}. {model.Validate()}")],
                Solver: Statistics(solver, hasSolution: false))
        };
    }

    private static SolveResult ReadSchedule(SchedulingProblem problem, IEnumerable<Choice> choices, CpSolver solver, CpSolverStatus status)
    {
        var assignments = choices.Where(choice => solver.BooleanValue(choice.Selected))
            .Select(choice => choice.Assignment).ToArray();
        var validation = ScheduleValidator.Validate(problem, assignments);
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

    private static IReadOnlyList<SchedulingIssue> ExplainInfeasible(StaffingDemand[] demands)
    {
        var shortages = demands.Where(demand => demand.Candidates.Count < demand.Requirement.Count)
            .Select(demand => new SchedulingIssue("qualified_staff_shortage",
                $"Shift '{demand.Shift.Id}' at {demand.Shift.Start:yyyy-MM-dd HH:mm zzz} needs {demand.Requirement.Count} " +
                $"for '{demand.Requirement.Role}'. Only {demand.Candidates.Count} qualified members are available for the entire shift. " +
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

        return [new("combined_constraints",
            "The availability, role coverage and overlap constraints are infeasible together. Review shifts that share eligible members, " +
            "then try adding availability or moving a shift. This check did not isolate a specific bottleneck.")];
    }

    private sealed record Choice(Assignment Assignment, Shift Shift, BoolVar Selected, int Preference);
}
