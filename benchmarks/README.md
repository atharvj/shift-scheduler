# Scheduling benchmark

The same problems were passed to the greedy baseline and CP-SAT. Six synthetic datasets use two independent seeds at each size. Their generator plants a feasible assignment, then adds randomized qualifications, availability and preferences. The four hand-written examples include two infeasible problems and a feasible greedy trap.

Each dataset ran three times per algorithm, for 60 recorded runs. The first example warmed up both code paths before measurement. Algorithm order alternated across trials. CP-SAT used one worker, seed 1 and a 1.5-second native search limit. Elapsed times include building the model, searching and independently validating any returned schedule. They exclude startup, data generation and JSON output.

## Results

Apple M2 Pro, 10 CPU cores, 16 GB RAM, macOS 27.2.1 Arm64. .NET SDK 10.0.404, .NET runtime 10.0.15 and OR-Tools 9.15.6755. These measurements came from the Dec. 4, 2026 local run.

| Members × shifts | Seed | Greedy coverage | CP-SAT coverage and status | Median ms, greedy / CP-SAT | Median workload range in minutes, greedy / CP-SAT | Median preference points, greedy / CP-SAT |
| --- | ---: | ---: | --- | ---: | ---: | ---: |
| 10 × 20 | 1729 | 40/40 | 40/40, optimal | 0.258 / 95.065 | 240 / 180 | 70 / 70 |
| 10 × 20 | 52487 | 40/40 | 40/40, optimal | 0.278 / 124.817 | 180 / 105 | 69 / 73 |
| 30 × 60 | 1729 | 120/120 | 120/120, feasible | 0.873 / 1,504.987 | 135 / 120 | 188 / 299 |
| 30 × 60 | 52487 | 120/120 | 120/120, feasible | 0.571 / 1,504.564 | 105 / 120 | 171 / 262 |
| 100 × 200 | 1729 | 400/400 | 400/400, feasible | 10.810 / 1,542.605 | 120 / 210 | 840 / 1,190 |
| 100 × 200 | 52487 | 400/400 | 0/400 returned, unknown | 4.602 / 1,533.045 | 75 / — | 846 / — |

All complete schedules passed independent validation. CP-SAT proved optimality on both 10 × 20 datasets. At the time limit, greedy produced a smaller workload range and consequently a better weighted objective on seeds 30 × 60 / 52487 and 100 × 200 / 1729. CP-SAT found no schedule on 100 × 200 / 52487, although the generator and greedy both supplied complete assignments. Greedy ran faster on every dataset in this run.

| Example | Greedy | CP-SAT |
| --- | --- | --- |
| Event | Covered 3/3, with 9 preference points and a zero-minute workload range | Same objective of −9, proven optimal |
| Greedy trap | Covered 2/3 with one coverage violation | Covered 3/3, proven optimal |
| Qualified staff shortage | Covered 1/2 with one coverage violation | Proven infeasible, identified the unfilled role and the qualified headcount |
| Simultaneous staffing shortage | Covered 1/2 with one coverage violation | Proven infeasible, identified competing shifts and their shared eligible member |

[Raw results](milestone-1-results.json) include each schedule status, required and filled positions, validation issue count where a candidate was checked, preference points, workload range and elapsed time. Feasible CP-SAT runs also include the solver objective and lower bound. The same weighted objective is calculated from validated assignments for comparison with greedy. Partial schedules have no comparable objective. Preference points range from 0 to three times the number of required positions and summarize preferences in the supplied data. They do not measure participant satisfaction.

This initial benchmark uses a single machine, synthetic inputs and a fixed short wall-clock limit. Timing and the incumbent returned at that limit can change with system load. The results support investigating a validated greedy incumbent as a CP-SAT starting point, especially for larger inputs.

## Reproduce

From the repository root:

```sh
dotnet restore ShiftScheduler.slnx --locked-mode
dotnet build ShiftScheduler.slnx -c Release --no-restore --disable-build-servers -m:1
dotnet run --project benchmarks -c Release --no-build -- benchmarks/settings.json > benchmark-results.json
```

The [configuration](settings.json) pins trial counts, problem sizes, fixture paths, seeds and the time limit. [SyntheticProblems.cs](SyntheticProblems.cs) defines the generator. A run writes JSON to standard output so new measurements can be saved without overwriting the reference results.
