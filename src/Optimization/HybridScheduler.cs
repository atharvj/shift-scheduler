using System.Diagnostics;
using ShiftScheduler.Scheduling;

namespace ShiftScheduler.Optimization;

public enum SolutionSource
{
    None,
    Greedy,
    CpSat,
    Manual
}

public sealed record HybridResult(SolveResult Selected, SolutionSource Source, ScheduleStatus? SolverStatus,
    SolverStatistics? SolverStatistics)
{
    public bool ProvenOptimal => Source == SolutionSource.CpSat && Selected.Status == ScheduleStatus.Optimal;
}

public static class HybridScheduler
{
    public static HybridResult Solve(SchedulingProblem problem, TimeSpan budget, CancellationToken cancellationToken = default)
    {
        cancellationToken.ThrowIfCancellationRequested();
        if (budget <= TimeSpan.Zero || budget > CpSatScheduler.MaximumSolveTime)
        {
            return new(new(ScheduleStatus.InvalidInput, [],
                [new("solve_limit", "Use a positive scheduling budget of at most 300 seconds.")]), SolutionSource.None, null, null);
        }

        var started = Stopwatch.GetTimestamp();
        SolveResult greedy;
        using (var preparation = CancellationTokenSource.CreateLinkedTokenSource(cancellationToken))
        {
            preparation.CancelAfter(budget);
            try
            {
                greedy = GreedyScheduler.SolveCancellable(problem, preparation.Token);
            }
            catch (OperationCanceledException) when (!cancellationToken.IsCancellationRequested)
            {
                return new(CpSatScheduler.BudgetExpired(), SolutionSource.None, null, null);
            }
        }

        cancellationToken.ThrowIfCancellationRequested();
        if (greedy.Status == ScheduleStatus.InvalidInput)
        {
            return new(greedy, SolutionSource.None, null, null);
        }

        var validGreedy = greedy is { Status: ScheduleStatus.Feasible, Validation.IsValid: true } ? greedy : null;
        var remaining = budget - Stopwatch.GetElapsedTime(started);
        if (remaining <= TimeSpan.Zero)
        {
            return new(validGreedy ?? CpSatScheduler.BudgetExpired(),
                validGreedy is null ? SolutionSource.None : SolutionSource.Greedy, null, null);
        }

        var solver = CpSatScheduler.SolveWithinBudget(problem, remaining, validGreedy?.Assignments, cancellationToken);
        var selected = Select(validGreedy, solver);
        return solver.Solver is null ? selected with { SolverStatus = null } : selected;
    }

    internal static HybridResult Select(SolveResult? greedy, SolveResult solver)
    {
        greedy = greedy is { Status: ScheduleStatus.Feasible, Validation.IsValid: true, Validation.Quality: not null } ? greedy : null;
        if (solver is { Status: ScheduleStatus.Optimal or ScheduleStatus.Feasible, Validation.IsValid: true, Validation.Quality: not null } &&
            (greedy is null || IsBetter(solver.Validation.Quality, greedy.Validation!.Quality!) ||
             (solver.Status == ScheduleStatus.Optimal && !IsBetter(greedy.Validation!.Quality!, solver.Validation.Quality))))
        {
            return new(solver, SolutionSource.CpSat, solver.Status, solver.Solver);
        }

        if (greedy is not null)
        {
            return new(greedy, SolutionSource.Greedy, solver.Status, solver.Solver);
        }

        return new(solver, SolutionSource.None, solver.Status, solver.Solver);
    }

    private static bool IsBetter(ScheduleQuality candidate, ScheduleQuality incumbent) =>
        candidate.WorkloadRangeMinutes < incumbent.WorkloadRangeMinutes ||
        (candidate.WorkloadRangeMinutes == incumbent.WorkloadRangeMinutes && candidate.PreferencePoints > incumbent.PreferencePoints);
}
