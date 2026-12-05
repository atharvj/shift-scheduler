using ShiftScheduler.Optimization;
using ShiftScheduler.Scheduling;

namespace ShiftScheduler.Api.Jobs;

public interface IScheduleRunner
{
    Task<HybridResult> RunAsync(SchedulingProblem problem, TimeSpan budget, CancellationToken cancellationToken);
}

internal sealed class HybridScheduleRunner : IScheduleRunner
{
    public Task<HybridResult> RunAsync(SchedulingProblem problem, TimeSpan budget, CancellationToken cancellationToken) =>
        Task.Run(() => HybridScheduler.Solve(problem, budget, cancellationToken), cancellationToken);
}

internal sealed class JobSignal
{
    private readonly object _lock = new();
    private Guid _jobId;
    private CancellationTokenSource? _running;

    internal void Register(Guid jobId, CancellationTokenSource cancellation)
    {
        lock (_lock)
        {
            _jobId = jobId;
            _running = cancellation;
        }
    }

    internal void Unregister()
    {
        lock (_lock)
        {
            _running = null;
        }
    }

    internal void Cancel(Guid jobId)
    {
        lock (_lock)
        {
            if (_jobId == jobId)
            {
                _running?.Cancel();
            }
        }
    }
}
